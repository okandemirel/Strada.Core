using System.Linq;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.ECS;
using Strada.Core.ECS.World;
using Strada.Core.Editor.DataProviders;
using Strada.Core.Editor.DataProviders.Models;

namespace Strada.Core.Editor.Tests.DataProviders
{
    /// <summary>
    /// EDX-04: StartLogging set a flag and waited for records that no runtime path produced.
    /// The provider now attaches itself to the bus as its <see cref="IMessageObserver"/>.
    /// </summary>
    [TestFixture]
    public class BusDataProviderTests
    {
        struct Ping { public int Value; }
        struct Sig { }
        struct Q : IQuery<int> { }

        private EventBus _bus;
        private BusDataProvider _provider;

        [SetUp]
        public void SetUp()
        {
            _bus = new EventBus();
            _provider = BusDataProvider.Instance;
            _provider.StopLogging();
            _provider.ClearLog();
        }

        [TearDown]
        public void TearDown()
        {
            _provider.StopLogging();
            _provider.ClearLog();
            _bus.Dispose();
        }

        [Test]
        public void WhileLogging_TheBusTrafficLandsInTheLog()
        {
            _provider.StartLogging();
            _provider.AttachTo(_bus);
            Assert.That(_bus.Observer, Is.Not.Null, "StartLogging/AttachTo must install the observer");

            _bus.Subscribe<Ping>(_ => { });
            _bus.Publish(new Ping { Value = 9 });
            _bus.RegisterSignalHandler<Sig>(_ => { });
            _bus.Send(new Sig());
            _bus.RegisterQueryHandler<Q, int>(_ => 1);
            _bus.Query<Q, int>(new Q());

            var entries = _provider.GetLogEntries();
            Assert.That(entries.Select(e => e.Kind), Is.EqualTo(new[] { MessageKind.Event, MessageKind.Command, MessageKind.Query }));
            Assert.That(entries[0].MessageType, Is.EqualTo(typeof(Ping)));
            Assert.That(entries[0].SubscriberCount, Is.EqualTo(1));
            Assert.That(((Ping)entries[0].Payload).Value, Is.EqualTo(9));
            Assert.That(entries[1].HasHandler, Is.True);
            Assert.That(entries[2].HasHandler, Is.True);
        }

        // M09-82: every other test hands the bus over through AttachTo, so the attach that
        // StartLogging does on its own, to the current World's bus, was never exercised.
        [Test]
        public void StartLogging_AttachesToTheCurrentWorldsBus()
        {
            var world = new ECSBuilder().AsCurrent().Build();
            try
            {
                Assert.That(World.Current, Is.SameAs(world));

                _provider.StartLogging();

                Assert.That(world.EventBus.Observer, Is.Not.Null, "StartLogging must attach to World.Current's bus by itself");
                world.EventBus.Subscribe<Ping>(_ => { });
                world.EventBus.Publish(new Ping { Value = 4 });
                var entries = _provider.GetLogEntries();
                Assert.That(entries, Has.Count.EqualTo(1));
                Assert.That(((Ping)entries[0].Payload).Value, Is.EqualTo(4));

                _provider.StopLogging();
                Assert.That(world.EventBus.Observer, Is.Null);
            }
            finally
            {
                _provider.StopLogging();
                world.Dispose();
            }
        }

        [Test]
        public void StopLogging_DetachesAndStopsRecording()
        {
            _provider.StartLogging();
            _provider.AttachTo(_bus);
            _provider.StopLogging();

            Assert.That(_bus.Observer, Is.Null, "the bus must not keep calling into a provider that stopped");
            _bus.Publish(new Ping());
            Assert.That(_provider.GetLogEntries(), Is.Empty);
        }

        [Test]
        public void Detach_LeavesAForeignObserverAlone()
        {
            var other = new NullObserver();
            _provider.StartLogging();
            _provider.AttachTo(_bus);
            _bus.Observer = other;

            _provider.StopLogging();

            Assert.That(_bus.Observer, Is.SameAs(other));
        }

        // M10-74: StartLogging attached once to the bus World.Current had at that moment. A
        // World created (or replaced) afterwards was never watched.
        [Test]
        public void WhileLogging_TheProviderFollowsANewAmbientBus()
        {
            _provider.StartLogging();
            _provider.FollowAmbientBus(_bus);

            Assert.That(_bus.Observer, Is.Not.Null, "the bus that became ambient after StartLogging must be observed");
            _bus.Publish(new Ping { Value = 3 });
            Assert.That(_provider.GetLogEntries().Count, Is.EqualTo(1));

            var next = new EventBus();
            try
            {
                _provider.FollowAmbientBus(next);
                Assert.That(next.Observer, Is.Not.Null, "a replaced world's bus is followed");
                Assert.That(_bus.Observer, Is.Null, "and the old one is let go");
            }
            finally
            {
                _provider.StopLogging();
                next.Dispose();
            }
        }

        [Test]
        public void AnExplicitAttach_IsNotOverriddenByTheAmbientBus()
        {
            var ambient = new EventBus();
            try
            {
                _provider.StartLogging();
                _provider.AttachTo(_bus);
                _provider.FollowAmbientBus(ambient);

                Assert.That(_bus.Observer, Is.Not.Null);
                Assert.That(ambient.Observer, Is.Null);
            }
            finally
            {
                _provider.StopLogging();
                ambient.Dispose();
            }
        }

        [Test]
        public void NotLogging_TheAmbientBusIsLeftAlone()
        {
            _provider.FollowAmbientBus(_bus);
            Assert.That(_bus.Observer, Is.Null);
        }

        sealed class NullObserver : IMessageObserver
        {
            public void OnEvent(System.Type eventType, object payload, int subscriberCount) { }
            public void OnSignal(System.Type signalType, object payload, bool handled) { }
            public void OnQuery(System.Type queryType, object payload, double milliseconds, bool handled) { }
        }
    }
}
