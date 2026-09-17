using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    /// <summary>
    /// EDX-04: the editor's message log had no runtime hook, so it stayed empty forever.
    /// <see cref="EventBus.Observer"/> is that hook; every dispatch path must report to it,
    /// and nothing must be reported once it is detached.
    /// </summary>
    [TestFixture]
    public class EventBusObserverTests
    {
        struct Ping { public int Value; }
        struct Sig { public int Value; }
        struct Q : IQuery<int> { public int Value; }
        struct Unhandled : IQuery<int> { }

        sealed class Recorder : IMessageObserver
        {
            public readonly List<(string kind, Type type, object payload, bool handled, int count, double ms)> Calls = new();
            public void OnEvent(Type eventType, object payload, int subscriberCount) => Calls.Add(("event", eventType, payload, subscriberCount > 0, subscriberCount, 0));
            public void OnSignal(Type signalType, object payload, bool handled) => Calls.Add(("signal", signalType, payload, handled, 0, 0));
            public void OnQuery(Type queryType, object payload, double milliseconds, bool handled) => Calls.Add(("query", queryType, payload, handled, 0, milliseconds));
        }

        private EventBus _bus;
        private Recorder _observer;

        [SetUp]
        public void SetUp()
        {
            _bus = new EventBus();
            _observer = new Recorder();
            _bus.Observer = _observer;
        }

        [TearDown]
        public void TearDown() => _bus.Dispose();

        [Test]
        public void Publish_ReportsTypePayloadAndSubscriberCount()
        {
            _bus.Subscribe<Ping>(_ => { });
            _bus.Subscribe<Ping>(_ => { });

            _bus.Publish(new Ping { Value = 7 });

            Assert.That(_observer.Calls, Has.Count.EqualTo(1));
            var call = _observer.Calls[0];
            Assert.That(call.kind, Is.EqualTo("event"));
            Assert.That(call.type, Is.EqualTo(typeof(Ping)));
            Assert.That(((Ping)call.payload).Value, Is.EqualTo(7));
            Assert.That(call.count, Is.EqualTo(2));
        }

        [Test]
        public void Publish_WithNoSubscribers_ReportsZero()
        {
            _bus.Publish(new Ping());
            Assert.That(_observer.Calls[0].count, Is.EqualTo(0));
        }

        [Test]
        public void Send_ReportsHandledAndUnhandled()
        {
            _bus.RegisterSignalHandler<Sig>(_ => { });
            _bus.Send(new Sig { Value = 3 });

            Assert.That(_observer.Calls[0].kind, Is.EqualTo("signal"));
            Assert.That(_observer.Calls[0].handled, Is.True);
            Assert.That(((Sig)_observer.Calls[0].payload).Value, Is.EqualTo(3));

            Assert.Throws<InvalidOperationException>(() => _bus.Send(new Ping()));
            Assert.That(_observer.Calls[1].type, Is.EqualTo(typeof(Ping)));
            Assert.That(_observer.Calls[1].handled, Is.False, "an unhandled signal is still worth seeing in the log");
        }

        [Test]
        public void Query_ReportsTimingAndHandled()
        {
            _bus.RegisterQueryHandler<Q, int>(q => q.Value * 2);

            Assert.That(_bus.Query<Q, int>(new Q { Value = 21 }), Is.EqualTo(42));
            Assert.That(_observer.Calls[0].kind, Is.EqualTo("query"));
            Assert.That(_observer.Calls[0].handled, Is.True);
            Assert.That(_observer.Calls[0].ms, Is.GreaterThanOrEqualTo(0));

            Assert.Throws<InvalidOperationException>(() => _bus.Query<Unhandled, int>(new Unhandled()));
            Assert.That(_observer.Calls[1].handled, Is.False);
        }

        [Test]
        public async Task AsyncPaths_ReportToo()
        {
            _bus.RegisterAsyncSignalHandler<Sig>(async (s, ct) => { await Task.Yield(); });
            await _bus.SendAsync(new Sig { Value = 1 }).ConfigureAwait(false);

            Assert.That(_observer.Calls, Has.Count.EqualTo(1));
            Assert.That(_observer.Calls[0].kind, Is.EqualTo("signal"));
            Assert.That(_observer.Calls[0].handled, Is.True);
        }

        [Test]
        public void AHandlerThatThrows_IsStillReportedAndTheExceptionStillPropagates()
        {
            _bus.RegisterSignalHandler<Sig>(_ => throw new InvalidOperationException("handler failed"));
            _bus.RegisterQueryHandler<Q, int>(_ => throw new InvalidOperationException("query failed"));

            var ex = Assert.Throws<InvalidOperationException>(() => _bus.Send(new Sig()));
            Assert.That(ex.Message, Is.EqualTo("handler failed"), "the handler's own exception reaches the caller");
            Assert.That(_observer.Calls[0].kind, Is.EqualTo("signal"));
            Assert.That(_observer.Calls[0].handled, Is.True, "a failed dispatch is still a dispatch the observer sees");

            Assert.Throws<InvalidOperationException>(() => _bus.Query<Q, int>(new Q()));
            Assert.That(_observer.Calls[1].kind, Is.EqualTo("query"));
        }

        sealed class ThrowingObserver : IMessageObserver
        {
            public void OnEvent(Type eventType, object payload, int subscriberCount) => throw new Exception("observer broke");
            public void OnSignal(Type signalType, object payload, bool handled) => throw new Exception("observer broke");
            public void OnQuery(Type queryType, object payload, double milliseconds, bool handled) => throw new Exception("observer broke");
        }

        [Test]
        public void AnObserverThatThrows_DoesNotFailTheDispatch()
        {
            _bus.Observer = new ThrowingObserver();
            int got = 0;
            _bus.Subscribe<Ping>(p => got = p.Value);
            _bus.RegisterSignalHandler<Sig>(s => got += s.Value);
            _bus.RegisterQueryHandler<Q, int>(q => q.Value);
            UnityEngine.TestTools.LogAssert.ignoreFailingMessages = true;

            Assert.DoesNotThrow(() => _bus.Publish(new Ping { Value = 5 }));
            Assert.DoesNotThrow(() => _bus.Send(new Sig { Value = 2 }));
            Assert.That(_bus.Query<Q, int>(new Q { Value = 9 }), Is.EqualTo(9));
            Assert.That(got, Is.EqualTo(7));
        }

        [Test]
        public void SubscriberCount_IsTheOneThePublishUsed()
        {
            Strada.Core.SubscriptionToken token = null;
            token = _bus.Subscribe<Ping>(_ => token.Dispose());
            _bus.Subscribe<Ping>(_ => { });

            _bus.Publish(new Ping());

            Assert.That(_observer.Calls[0].count, Is.EqualTo(2), "counted before the callbacks, one of which unsubscribed");
            Assert.That(_bus.GetSubscriberCount<Ping>(), Is.EqualTo(1));
        }

        [Test]
        public void TypedDiagnostics_AnswerByRuntimeType()
        {
            Assert.That(_bus.HasSignalHandler(typeof(Sig)), Is.False);
            _bus.RegisterSignalHandler<Sig>(_ => { });
            Assert.That(_bus.HasSignalHandler(typeof(Sig)), Is.True);

            Assert.That(_bus.GetSubscriberCount(typeof(Ping)), Is.EqualTo(0));
            _bus.Subscribe<Ping>(_ => { });
            Assert.That(_bus.GetSubscriberCount(typeof(Ping)), Is.EqualTo(1));
            var delegates = new List<Delegate>();
            _bus.GetSubscribers(typeof(Ping), delegates);
            Assert.That(delegates, Has.Count.EqualTo(1));
        }

        [Test]
        public void Detached_ObserverSeesNothing()
        {
            _bus.Observer = null;
            _bus.Subscribe<Ping>(_ => { });
            _bus.Publish(new Ping());
            Assert.That(_observer.Calls, Is.Empty);
        }

        [Test]
        public void NoObserver_DispatchStillWorks()
        {
            _bus.Observer = null;
            int got = 0;
            _bus.Subscribe<Ping>(p => got = p.Value);
            _bus.Publish(new Ping { Value = 5 });
            Assert.That(got, Is.EqualTo(5));
        }
    }
}
