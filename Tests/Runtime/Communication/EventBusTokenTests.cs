using NUnit.Framework;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    /// <summary>
    /// RT-07: a subscription token disposed after the bus was cleared unsubscribed from the
    /// channel that had since taken the slot — an old scope's cleanup silently removing a new
    /// subscription made with the same delegate.
    /// </summary>
    [TestFixture]
    public class EventBusTokenTests
    {
        private struct Ping { }

        [Test]
        public void TokenFromBeforeClear_DoesNotRemoveASubscriptionMadeAfterIt()
        {
            using var bus = new EventBus();
            var received = 0;
            void Handler(Ping _) => received++;

            var old = bus.Subscribe<Ping>(Handler);
            bus.Clear();
            using var current = bus.Subscribe<Ping>(Handler);

            old.Dispose();

            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(1), "the new subscription must survive the old token");
            bus.Publish(new Ping());
            Assert.That(received, Is.EqualTo(1));
        }

        [Test]
        public void Token_RemovesExactlyItsOwnSubscription()
        {
            using var bus = new EventBus();
            void Handler(Ping _) { }
            var first = bus.Subscribe<Ping>(Handler);
            var second = bus.Subscribe<Ping>(Handler);

            first.Dispose();

            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(1));
            second.Dispose();
            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(0));
        }
    }
}
