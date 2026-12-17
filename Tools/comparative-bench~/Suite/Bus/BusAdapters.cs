using System;
using MessagePipe;
using Strada.Core.Communication;
using Zenject;

namespace Strada.ComparativeBench.Bus
{
    public struct Payload { public int Value; }

    /// <summary>
    /// What a churn run did. The adapter bumps Subscribed/Removed after each completed library
    /// call; the churn handler bumps Calls and records its id when it is invoked. An untimed
    /// publish then shows whether exactly one handler (the last one) is still live.
    /// </summary>
    public sealed class ChurnStats
    {
        public long Subscribed, Removed, Calls;
        public int LastId = -1;
        public void Clear() { Subscribed = 0; Removed = 0; Calls = 0; LastId = -1; }
    }

    /// <summary>A publish/subscribe bus: N handlers receive a struct message.</summary>
    public interface IBusAdapter : IDisposable
    {
        string Name { get; }
        /// <summary>Subscribes <paramref name="count"/> handlers that add the payload to <see cref="Total"/>.</summary>
        void Subscribe(int count);
        void Publish(Payload p);
        /// <summary>
        /// One churn op: subscribes a new handler tagged <paramref name="id"/> and unsubscribes
        /// the handler of the previous op. Exactly one churn handler stays live between ops, so
        /// an untimed publish afterwards shows which one survived.
        /// </summary>
        void ChurnOp(int id);
        /// <summary>Untimed: drops the live churn handler, subscribes the handler with id 0, then clears <see cref="Churn"/>.</summary>
        void ChurnReset();
        ChurnStats Churn { get; }
        long Total { get; }
        /// <summary>Handler invocations from <see cref="Subscribe"/>'s handlers: one per delivery, whatever the payload.</summary>
        long Deliveries { get; }
    }

    public sealed class CSharpEventAdapter : IBusAdapter
    {
        public string Name => "C# event";
        private event Action<Payload> Handlers;
        private long _total;
        public long Total => _total;
        public void Subscribe(int count) { for (int i = 0; i < count; i++) Handlers += Handler(i); }
        private Action<Payload> Handler(int k) => p => { _total += p.Value; _deliveries++; };
        private long _deliveries;
        public long Deliveries => _deliveries;
        public void Publish(Payload p) => Handlers?.Invoke(p);
        private Action<Payload> _churn;
        public ChurnStats Churn { get; } = new ChurnStats();
        public void ChurnOp(int id)
        {
            var st = Churn;
            Action<Payload> h = p => { st.Calls++; st.LastId = id; };
            Handlers += h; st.Subscribed++;
            if (_churn != null) { Handlers -= _churn; st.Removed++; }
            _churn = h;
        }
        public void ChurnReset() { Handlers -= _churn; _churn = null; ChurnOp(0); Churn.Clear(); }
        public void Dispose() { Handlers = null; }
    }

    public sealed class StradaBusAdapter : IBusAdapter
    {
        public string Name => "Strada EventBus";
        private readonly EventBus _bus = new EventBus();
        private long _total;
        public long Total => _total;
        public void Subscribe(int count) { for (int i = 0; i < count; i++) { int k = i; _bus.Subscribe<Payload>(p => { _total += p.Value + k * 0; _deliveries++; }); } }
        private long _deliveries;
        public long Deliveries => _deliveries;
        public void Publish(Payload p) => _bus.Publish(p);
        private Strada.Core.SubscriptionToken _churn;
        public ChurnStats Churn { get; } = new ChurnStats();
        public void ChurnOp(int id)
        {
            var st = Churn;
            var t = _bus.Subscribe<Payload>(p => { st.Calls++; st.LastId = id; }); st.Subscribed++;
            if (_churn != null) { _churn.Dispose(); st.Removed++; }
            _churn = t;
        }
        public void ChurnReset() { _churn?.Dispose(); _churn = null; ChurnOp(0); Churn.Clear(); }
        public void Dispose() => _bus.Dispose();
    }

    public sealed class MessagePipeAdapter : IBusAdapter
    {
        public string Name => "MessagePipe";
        private readonly MessagePipe.IPublisher<Payload> _publisher;
        private readonly MessagePipe.ISubscriber<Payload> _subscriber;
        private readonly System.Collections.Generic.List<IDisposable> _subs = new System.Collections.Generic.List<IDisposable>();
        private long _total;
        public long Total => _total;
        public MessagePipeAdapter()
        {
            var builder = new MessagePipe.BuiltinContainerBuilder();
            builder.AddMessagePipe();
            builder.AddMessageBroker<Payload>();
            var provider = builder.BuildServiceProvider();
            MessagePipe.GlobalMessagePipe.SetProvider(provider);
            _publisher = MessagePipe.GlobalMessagePipe.GetPublisher<Payload>();
            _subscriber = MessagePipe.GlobalMessagePipe.GetSubscriber<Payload>();
        }
        public void Subscribe(int count) { for (int i = 0; i < count; i++) { int k = i; _subs.Add(_subscriber.Subscribe(p => { _total += p.Value + k * 0; _deliveries++; })); } }
        private long _deliveries;
        public long Deliveries => _deliveries;
        public void Publish(Payload p) => _publisher.Publish(p);
        private IDisposable _churn;
        public ChurnStats Churn { get; } = new ChurnStats();
        public void ChurnOp(int id)
        {
            var st = Churn;
            var d = _subscriber.Subscribe(p => { st.Calls++; st.LastId = id; }); st.Subscribed++;
            if (_churn != null) { _churn.Dispose(); st.Removed++; }
            _churn = d;
        }
        public void ChurnReset() { _churn?.Dispose(); _churn = null; ChurnOp(0); Churn.Clear(); }
        public void Dispose() { _churn?.Dispose(); _churn = null; foreach (var s in _subs) s.Dispose(); _subs.Clear(); }
    }

    public sealed class ZenjectSignalBusAdapter : IBusAdapter
    {
        private sealed class Slot { private readonly ZenjectSignalBusAdapter _o; public Slot(ZenjectSignalBusAdapter o) => _o = o; public void Handle(Payload p) { _o._total += p.Value; _o._deliveries++; } }
        private long _deliveries;
        public long Deliveries => _deliveries;
        public string Name => "Zenject SignalBus";
        private readonly Zenject.SignalBus _bus;
        private readonly System.Collections.Generic.List<Action<Payload>> _handlers = new System.Collections.Generic.List<Action<Payload>>();
        private long _total;
        public long Total => _total;
        public ZenjectSignalBusAdapter()
        {
            var container = new Zenject.DiContainer();
            Zenject.SignalBusInstaller.Install(container);
            container.DeclareSignal<Payload>();
            _bus = container.Resolve<Zenject.SignalBus>();
        }
        public void Subscribe(int count)
        {
            // Each handler has its own target object: Zenject refuses to subscribe an equal delegate twice.
            for (int i = 0; i < count; i++) { Action<Payload> h = new Slot(this).Handle; _handlers.Add(h); _bus.Subscribe(h); }
        }
        public void Publish(Payload p) => _bus.Fire(p);
        // Each churn handler closes over its own id, so no two live delegates are equal (Zenject refuses duplicates).
        private Action<Payload> _churn;
        public ChurnStats Churn { get; } = new ChurnStats();
        public void ChurnOp(int id)
        {
            var st = Churn;
            Action<Payload> h = p => { st.Calls++; st.LastId = id; };
            _bus.Subscribe(h); st.Subscribed++;
            if (_churn != null) { _bus.TryUnsubscribe(_churn); st.Removed++; }
            _churn = h;
        }
        public void ChurnReset() { if (_churn != null) _bus.TryUnsubscribe(_churn); _churn = null; ChurnOp(0); Churn.Clear(); }
        public void Dispose() { if (_churn != null) _bus.TryUnsubscribe(_churn); _churn = null; foreach (var h in _handlers) _bus.TryUnsubscribe(h); _handlers.Clear(); }
    }
}
