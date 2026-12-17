using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    /// <summary>
    /// The guarantees a publish makes about subscriptions that change while it runs, and the
    /// observer's claim to see every publish. These were lost when the channel started
    /// writing into the live handler array instead of replacing it.
    /// </summary>
    [TestFixture]
    public class EventBusPublishSemanticsTests
    {
        private struct Ping { public int Value; }
        private struct NeverSubscribed { public int Value; }

        sealed class Recorder : IMessageObserver
        {
            public readonly List<(Type type, int subscribers)> Events = new List<(Type, int)>();
            public void OnEvent(Type eventType, object payload, int subscriberCount) => Events.Add((eventType, subscriberCount));
            public void OnSignal(Type signalType, object payload, bool handled) { }
            public void OnQuery(Type queryType, object payload, double milliseconds, bool handled) { }
        }

        [Test]
        public void Observer_SeesAPublishOfATypeNobodyEverSubscribedTo()
        {
            // A bus whose channel array has never grown to this event's id still has to
            // report the publish: no subscriber is a subscriber count of zero, not silence.
            using var bus = new EventBus();
            var observer = new Recorder();
            bus.Observer = observer;

            bus.Publish(new NeverSubscribed { Value = 7 });

            Assert.That(observer.Events.Count, Is.EqualTo(1), "the observer was not told about the publish");
            Assert.That(observer.Events[0].type, Is.EqualTo(typeof(NeverSubscribed)));
            Assert.That(observer.Events[0].subscribers, Is.EqualTo(0));
        }

        [Test]
        public void AHandlerThatUnsubscribesTheLastOtherHandler_DoesNotCutThePublishShort()
        {
            using var bus = new EventBus();
            var order = new List<string>();
            SubscriptionToken second = null;

            bus.Subscribe<Ping>(_ => { order.Add("first"); second.Dispose(); });
            second = bus.Subscribe<Ping>(_ => order.Add("second"));

            bus.Publish(new Ping { Value = 1 });

            Assert.That(order, Is.EqualTo(new[] { "first", "second" }),
                "the publish walks the handlers that existed when it began");

            order.Clear();
            bus.Publish(new Ping { Value = 2 });
            Assert.That(order, Is.EqualTo(new[] { "first" }), "the next publish sees the removal");
        }

        [Test]
        public void AHandlerThatSubscribesDuringAPublish_DoesNotReceiveThatPublish()
        {
            using var bus = new EventBus();
            var order = new List<string>();
            SubscriptionToken added = null;

            bus.Subscribe<Ping>(_ =>
            {
                order.Add("first");
                added ??= bus.Subscribe<Ping>(__ => order.Add("added"));
            });

            bus.Publish(new Ping { Value = 1 });
            Assert.That(order, Is.EqualTo(new[] { "first" }),
                "a handler subscribed during a publish must not receive the event that subscribed it");

            order.Clear();
            bus.Publish(new Ping { Value = 2 });
            Assert.That(order, Is.EqualTo(new[] { "first", "added" }));

            added.Dispose();
        }

        [Test]
        public void TheSameDelegateSubscribedTwice_LosesTheSubscriptionItsOwnTokenMade()
        {
            // A, B, A with ONE delegate instance for both A subscriptions: disposing the
            // first token must leave B ahead of the surviving A, not reorder them.
            using var bus = new EventBus();
            var order = new List<string>();
            Action<Ping> a = _ => order.Add("A");

            var firstA = bus.Subscribe(a);
            bus.Subscribe<Ping>(_ => order.Add("B"));
            bus.Subscribe(a);

            firstA.Dispose();
            bus.Publish(new Ping { Value = 1 });

            Assert.That(order, Is.EqualTo(new[] { "B", "A" }));
        }

        [Test]
        public void CountAndSubscriberList_FollowTheHandlerArray()
        {
            using var bus = new EventBus();
            var one = bus.Subscribe<Ping>(_ => { });
            var two = bus.Subscribe<Ping>(_ => { });
            Assert.That(bus.GetSubscriberCount(typeof(Ping)), Is.EqualTo(2));

            one.Dispose();
            Assert.That(bus.GetSubscriberCount(typeof(Ping)), Is.EqualTo(1));

            var handlers = new List<Delegate>();
            bus.GetSubscribers(typeof(Ping), handlers);
            Assert.That(handlers.Count, Is.EqualTo(1));

            two.Dispose();
            Assert.That(bus.GetSubscriberCount(typeof(Ping)), Is.EqualTo(0));
        }
    }
}
