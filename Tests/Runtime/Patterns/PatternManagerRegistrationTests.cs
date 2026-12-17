using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Patterns;
using Strada.Core.Patterns.Interfaces;

namespace Strada.Core.Tests.Tests.Runtime.Patterns
{
    /// <summary>
    /// M04-06: registering a component while <see cref="PatternManager.Initialize"/> runs threw
    /// "Collection was modified", and one registered after it was ticked without ever being
    /// initialized. Plain interface implementations count their own calls; Base guards its
    /// Initialize and would hide a double call.
    /// </summary>
    [TestFixture]
    public class PatternManagerRegistrationTests
    {
        private sealed class CountingController : IController, ITickable
        {
            public string Name;
            public List<string> Log;
            public int Initialized;
            public int Ticks;
            public int TicksBeforeInitialize;
            public bool ThrowOnInitialize;
            public Action OnInit;
            public void Initialize()
            {
                Initialized++;
                Log?.Add(Name);
                if (ThrowOnInitialize) throw new InvalidOperationException("controller refused to start");
                OnInit?.Invoke();
            }
            public void Tick(float deltaTime)
            {
                Ticks++;
                if (Initialized == 0) TicksBeforeInitialize++;
            }
        }

        private sealed class CountingService : IService, ITickable
        {
            public string Name;
            public List<string> Log;
            public int Initialized;
            public int Ticks;
            public int TicksBeforeInitialize;
            public Action OnInit;
            public void Initialize()
            {
                Initialized++;
                Log?.Add(Name);
                OnInit?.Invoke();
            }
            public void Tick(float deltaTime)
            {
                Ticks++;
                if (Initialized == 0) TicksBeforeInitialize++;
            }
        }

        /// <summary>Equal to every other instance, as a record with no state is.</summary>
        private sealed class AlwaysEqualService : IService
        {
            public int Initialized;
            public void Initialize() => Initialized++;
            public override bool Equals(object obj) => obj is AlwaysEqualService;
            public override int GetHashCode() => 0;
        }

        private PatternManager _patterns;

        [SetUp]
        public void SetUp() => _patterns = new PatternManager();

        [TearDown]
        public void TearDown() => _patterns.Dispose();

        [Test]
        public void ControllerRegisteredDuringInitialize_IsInitializedOnce_AndTicked()
        {
            var child = new CountingController();
            var parent = new CountingController();
            parent.OnInit = () => _patterns.RegisterController(child);
            _patterns.RegisterController(parent);

            Assert.DoesNotThrow(() => _patterns.Initialize());
            _patterns.Update(0.016f);

            Assert.That(parent.Initialized, Is.EqualTo(1));
            Assert.That(child.Initialized, Is.EqualTo(1));
            Assert.That(parent.Ticks, Is.EqualTo(1));
            Assert.That(child.Ticks, Is.EqualTo(1));
        }

        [Test]
        public void ServiceRegisteredDuringInitialize_IsInitializedOnce_AndTicked()
        {
            var late = new CountingService();
            var first = new CountingService();
            first.OnInit = () => _patterns.RegisterService(late);
            _patterns.RegisterService(first);

            _patterns.Initialize();
            _patterns.Update(0.016f);

            Assert.That(first.Initialized, Is.EqualTo(1));
            Assert.That(late.Initialized, Is.EqualTo(1));
            Assert.That(first.Ticks, Is.EqualTo(1));
            Assert.That(late.Ticks, Is.EqualTo(1));
        }

        [Test]
        public void ComponentsRegisteredAfterInitialize_AreInitializedBeforeTheirFirstTick()
        {
            _patterns.Initialize();
            var controller = new CountingController();
            var service = new CountingService();

            _patterns.RegisterController(controller);
            _patterns.RegisterService(service);
            Assert.That(controller.Initialized, Is.EqualTo(1), "initialized by the registration, before any tick");
            Assert.That(service.Initialized, Is.EqualTo(1), "initialized by the registration, before any tick");
            _patterns.Update(0.016f);

            Assert.That(controller.Initialized, Is.EqualTo(1));
            Assert.That(controller.TicksBeforeInitialize, Is.EqualTo(0));
            Assert.That(controller.Ticks, Is.EqualTo(1));
            Assert.That(service.Initialized, Is.EqualTo(1));
            Assert.That(service.TicksBeforeInitialize, Is.EqualTo(0));
            Assert.That(service.Ticks, Is.EqualTo(1));
        }

        [Test]
        public void ServicesInitializeBeforeControllers_EvenAControllerRegisteredByAService()
        {
            var log = new List<string>();
            var c = new CountingController { Name = "C", Log = log };
            var a = new CountingService { Name = "A", Log = log, OnInit = () => _patterns.RegisterController(c) };
            var b = new CountingService { Name = "B", Log = log };
            _patterns.RegisterService(a);
            _patterns.RegisterService(b);

            _patterns.Initialize();

            Assert.That(log, Is.EqualTo(new[] { "A", "B", "C" }));
        }

        [Test]
        public void DistinctInstancesThatCompareEqual_AreBothRegistered()
        {
            var one = new AlwaysEqualService();
            var two = new AlwaysEqualService();

            _patterns.RegisterService(one);
            Assert.DoesNotThrow(() => _patterns.RegisterService(two), "duplicates are the same reference, not an equal one");
            _patterns.Initialize();

            Assert.That(one.Initialized, Is.EqualTo(1));
            Assert.That(two.Initialized, Is.EqualTo(1));
        }

        [Test]
        public void RegistrationAfterDispose_IsRejected()
        {
            _patterns.Initialize();
            _patterns.Dispose();
            var controller = new CountingController();
            var service = new CountingService();

            Assert.Throws<ObjectDisposedException>(() => _patterns.RegisterController(controller));
            Assert.Throws<ObjectDisposedException>(() => _patterns.RegisterService(service));
            Assert.That(controller.Initialized, Is.EqualTo(0));
            Assert.That(service.Initialized, Is.EqualTo(0));
        }

        [Test]
        public void ALateRegistrationWhoseInitializeThrows_IsNotLeftRegistered()
        {
            _patterns.Initialize();
            var broken = new CountingController { ThrowOnInitialize = true };

            Assert.Throws<InvalidOperationException>(() => _patterns.RegisterController(broken));
            _patterns.Update(0.016f);

            Assert.That(broken.Ticks, Is.EqualTo(0));
            Assert.That(_patterns.ControllerCount, Is.EqualTo(0));
        }
    }
}
