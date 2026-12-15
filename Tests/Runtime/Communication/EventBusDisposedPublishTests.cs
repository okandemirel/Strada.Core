using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    /// <summary>
    /// A disposed bus refuses every publish. Publish's fast path (a channel in the slot, no
    /// observer) does not read the disposed flag; it relies on Dispose emptying every slot, so
    /// each way into Publish is pinned here: a type with a channel, a type with an observer, a
    /// type that never had a channel, and a type whose id lies past this bus's channel array.
    /// </summary>
    [TestFixture]
    public class EventBusDisposedPublishTests
    {
        struct Ping { public int Value; }
        struct NeverSubscribed { }
        struct Nest<T> { }

        sealed class CountingObserver : IMessageObserver
        {
            public int Events;
            public void OnEvent(Type eventType, object payload, int subscriberCount) => Events++;
            public void OnSignal(Type signalType, object payload, bool handled) { }
            public void OnQuery(Type queryType, object payload, double milliseconds, bool handled) { }
        }

        [Test]
        public void Publish_AfterDispose_TypeWithSubscriber_ThrowsAndDeliversNothing()
        {
            var bus = new EventBus();
            int calls = 0;
            bus.Subscribe<Ping>(_ => calls++);
            bus.Publish(new Ping());

            bus.Dispose();

            Assert.Throws<ObjectDisposedException>(() => bus.Publish(new Ping()));
            Assert.Throws<ObjectDisposedException>(() => { var p = new Ping(); bus.Publish(ref p); });
            Assert.That(calls, Is.EqualTo(1), "only the publish made before Dispose may deliver");
        }

        [Test]
        public void Publish_AfterDispose_WithObserver_ThrowsAndReportsNothing()
        {
            var bus = new EventBus();
            var observer = new CountingObserver();
            bus.Observer = observer;
            bus.Subscribe<Ping>(_ => { });
            bus.Publish(new Ping());

            bus.Dispose();

            Assert.Throws<ObjectDisposedException>(() => bus.Publish(new Ping()));
            Assert.That(observer.Events, Is.EqualTo(1), "only the publish made before Dispose may be reported");
        }

        [Test]
        public void Publish_AfterDispose_TypeNeverSubscribed_Throws()
        {
            var bus = new EventBus();
            bus.Subscribe<Ping>(_ => { });

            bus.Dispose();

            Assert.Throws<ObjectDisposedException>(() => bus.Publish(new NeverSubscribed()));
        }

        [Test]
        public void Publish_AfterDispose_TypeIdPastTheChannelArray_Throws()
        {
            // Event type ids are process-wide and never reused, so among 65 types that have never
            // been published before, at least one has an id past a fresh bus's 64 channel slots.
            var publish = typeof(EventBus).GetMethods()
                .Single(m => m.Name == nameof(EventBus.Publish) && m.IsGenericMethodDefinition
                             && !m.GetParameters()[0].ParameterType.IsByRef);
            var bus = new EventBus();
            bus.Dispose();

            var type = typeof(Nest<>).MakeGenericType(typeof(EventBusDisposedPublishTests));
            for (int i = 0; i < 65; i++)
            {
                type = typeof(Nest<>).MakeGenericType(type);
                var closed = publish.MakeGenericMethod(type);
                var ex = Assert.Throws<TargetInvocationException>(() => closed.Invoke(bus, new[] { Activator.CreateInstance(type) }));
                Assert.That(ex.InnerException, Is.TypeOf<ObjectDisposedException>(), $"type #{i}");
            }
        }

        [Test]
        public void Subscribe_RacingDispose_DoesNotRefillAnEmptiedSlot()
        {
            // The race, made deterministic: the subscriber passes the disposed check, then
            // blocks on the bus lock, which this thread holds while it disposes (the lock is
            // reentrant). A channel created after that would give the disposed bus a slot the
            // fast path delivers through without throwing.
            var bus = new EventBus();
            var gate = typeof(EventBus).GetField("_lock", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(bus);
            Exception thrown = null;
            int delivered = 0;
            var subscriber = new System.Threading.Thread(() =>
            {
                try { bus.Subscribe<Ping>(_ => delivered++); }
                catch (Exception ex) { thrown = ex; }
            });

            System.Threading.Monitor.Enter(gate);
            try
            {
                subscriber.Start();
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while ((subscriber.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0 && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(1);
                Assert.That(subscriber.ThreadState & System.Threading.ThreadState.WaitSleepJoin, Is.Not.EqualTo((System.Threading.ThreadState)0),
                    "the subscriber never blocked on the bus lock");
                bus.Dispose();
            }
            finally { System.Threading.Monitor.Exit(gate); }
            Assert.That(subscriber.Join(TimeSpan.FromSeconds(10)), Is.True);

            Assert.That(thrown, Is.TypeOf<ObjectDisposedException>());
            Assert.Throws<ObjectDisposedException>(() => bus.Publish(new Ping()));
            Assert.That(delivered, Is.EqualTo(0));
        }

        [Test]
        public void Dispose_SecondCallerDuringTheFirstsClear_CannotPublishThroughALiveChannel()
        {
            // Thread A disposes and is held as Clear begins. Thread B then disposes and
            // publishes. Dispose must not return to B while A has set the flag but not yet
            // emptied the slots: B would see the flag, return, and its publish would take the
            // fast path through a channel that is still there.
            var bus = new EventBus();
            int delivered = 0;
            bus.Subscribe<Ping>(_ => delivered++);
            var reached = new System.Threading.ManualResetEventSlim();
            var release = new System.Threading.ManualResetEventSlim();
            typeof(EventBus).GetField("_clearStartingForTests", BindingFlags.NonPublic | BindingFlags.Instance)
                .SetValue(bus, (Action)(() => { reached.Set(); release.Wait(TimeSpan.FromSeconds(10)); }));

            var a = new System.Threading.Thread(() => bus.Dispose());
            Exception bThrew = null;
            var b = new System.Threading.Thread(() =>
            {
                bus.Dispose();
                try { bus.Publish(new Ping()); }
                catch (Exception ex) { bThrew = ex; }
            });
            try
            {
                a.Start();
                Assert.That(reached.Wait(TimeSpan.FromSeconds(10)), Is.True, "Dispose never reached Clear");
                b.Start();
                // B either finishes (Dispose let it through) or blocks on the bus lock.
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (b.IsAlive && (b.ThreadState & System.Threading.ThreadState.WaitSleepJoin) == 0 && DateTime.UtcNow < deadline)
                    System.Threading.Thread.Sleep(1);
            }
            finally { release.Set(); }
            Assert.That(a.Join(TimeSpan.FromSeconds(10)), Is.True);
            Assert.That(b.Join(TimeSpan.FromSeconds(10)), Is.True);

            Assert.That(bThrew, Is.TypeOf<ObjectDisposedException>());
            Assert.That(delivered, Is.EqualTo(0));
        }

        [Test]
        public void Subscribe_AfterDispose_Throws()
        {
            var bus = new EventBus();
            bus.Dispose();

            Assert.Throws<ObjectDisposedException>(() => bus.Subscribe<Ping>(_ => { }));
            Assert.Throws<ObjectDisposedException>(() => bus.Publish(new Ping()));
        }
    }
}
