using System;
using MessagePipe;
using Strada.Core.Communication;
using Zenject;

namespace Strada.ComparativeBench.Bus
{
    public struct Payload { public int Value; }

    /// <summary>A publish/subscribe bus: N handlers receive a struct message.</summary>
    public interface IBusAdapter : IDisposable
    {
        string Name { get; }
        /// <summary>Subscribes <paramref name="count"/> handlers that add the payload to <see cref="Total"/>.</summary>
        void Subscribe(int count);
        void Publish(Payload p);
        /// <summary>Subscribes one handler and removes it again.</summary>
        void SubscribeUnsubscribe();
        long Total { get; }
    }

    public sealed class CSharpEventAdapter : IBusAdapter
    {
        public string Name => "C# event";
        private event Action<Payload> Handlers;
        private long _total;
        public long Total => _total;
        public void Subscribe(int count) { for (int i = 0; i < count; i++) Handlers += Handler(i); }
        private Action<Payload> Handler(int k) => p => _total += p.Value;
        public void Publish(Payload p) => Handlers?.Invoke(p);
        public void SubscribeUnsubscribe() { Action<Payload> h = p => _total += p.Value; Handlers += h; Handlers -= h; }
        public void Dispose() { Handlers = null; }
    }

    public sealed class StradaBusAdapter : IBusAdapter
    {
        public string Name => "Strada EventBus";
        private readonly EventBus _bus = new EventBus();
        private long _total;
        public long Total => _total;
        public void Subscribe(int count) { for (int i = 0; i < count; i++) { int k = i; _bus.Subscribe<Payload>(p => _total += p.Value + k * 0); } }
        public void Publish(Payload p) => _bus.Publish(p);
        public void SubscribeUnsubscribe() { var t = _bus.Subscribe<Payload>(p => _total += p.Value); t.Dispose(); }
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
        public void Subscribe(int count) { for (int i = 0; i < count; i++) { int k = i; _subs.Add(_subscriber.Subscribe(p => _total += p.Value + k * 0)); } }
        public void Publish(Payload p) => _publisher.Publish(p);
        public void SubscribeUnsubscribe() { var d = _subscriber.Subscribe(p => _total += p.Value); d.Dispose(); }
        public void Dispose() { foreach (var s in _subs) s.Dispose(); _subs.Clear(); }
    }

    public sealed class ZenjectSignalBusAdapter : IBusAdapter
    {
        private sealed class Slot { private readonly ZenjectSignalBusAdapter _o; public Slot(ZenjectSignalBusAdapter o) => _o = o; public void Handle(Payload p) => _o._total += p.Value; }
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
        public void SubscribeUnsubscribe() { Action<Payload> h = p => _total += p.Value; _bus.Subscribe(h); _bus.TryUnsubscribe(h); }
        public void Dispose() { foreach (var h in _handlers) _bus.TryUnsubscribe(h); _handlers.Clear(); }
    }
}
