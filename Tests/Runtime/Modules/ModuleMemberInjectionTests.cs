using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.ECS.Systems;
using Strada.Core.Modules;
using Strada.Core.Patterns;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Modules
{
    /// <summary>
    /// M04-04: a service added to a module's Services list in the Inspector was registered with
    ///   constructor injection only, so a Service subclass resolved with Container and EventBus
    ///   null and every Subscribe/Publish was a silent no-op. The code path (RegisterService)
    ///   ran member injection.
    /// M04-05: a system in a module's Systems list that the container does not know was created
    ///   with Activator and never had its [Inject] members filled, although the docs show
    ///   [Inject] on a SystemBase.
    /// </summary>
    [TestFixture]
    public class ModuleMemberInjectionTests
    {
        public sealed class Clock { }

        public interface IScoreService { }

        public sealed class ScoreService : Service, IScoreService
        {
            public IContainer ExposedContainer => Container;
            public EventBus ExposedBus => EventBus;
        }

        public sealed class InspectorServicesModule : ModuleConfig
        {
            public void Declare(Lifetime lifetime) => _services.Add(new ServiceEntry(typeof(IScoreService), typeof(ScoreService), lifetime));
        }

        public sealed class InjectedSystem : SystemBase
        {
            public Clock Clock;
            public int Injections;

            [Inject]
            public void Inject(Clock clock)
            {
                Clock = clock;
                Injections++;
            }

            protected override void OnUpdate(float deltaTime) { }
        }

        public sealed class InspectorSystemsModule : ModuleConfig
        {
            public void Declare() => _systems.Add(new SystemEntry(typeof(InjectedSystem)));
        }

        public interface IClosingSystemAlias { }

        public sealed class ClosingSystem : SystemBase, IClosingSystemAlias
        {
            public static int Closes, Disposals;
            [DeConstruct] private void Close() => Closes++;
            protected override void OnUpdate(float deltaTime) { }
            protected override void OnDispose() => Disposals++;
        }

        public sealed class ContainerSystemsModule : ModuleConfig
        {
            public void Declare() => _systems.Add(new SystemEntry(typeof(ClosingSystem)));
        }

        [Test]
        public void AContainerBuiltSystem_HasItsDeConstructRun_Once_ByTheRunnerThatDisposesIt()
        {
            ClosingSystem.Closes = ClosingSystem.Disposals = 0;
            var module = ScriptableObject.CreateInstance<ContainerSystemsModule>();
            var entities = new Strada.Core.ECS.Core.EntityManager();
            try
            {
                module.Declare();
                var builder = new ContainerBuilder();
                builder.Register<ClosingSystem>();
                var container = builder.Build();
                var runner = new SystemRunner(entities, null, null, container);
                runner.AddSystemsFromConfig(module);
                runner.Initialize();

                runner.Dispose();
                Assert.That(ClosingSystem.Closes, Is.EqualTo(1), "the runner disposes it, so the runner runs its [DeConstruct]");
                container.Dispose();
                Assert.That(ClosingSystem.Closes, Is.EqualTo(1), "and the container does not run it again");
            }
            finally
            {
                entities.Dispose();
                Object.DestroyImmediate(module);
            }
        }

        // Review round 1, item 3: the container owned the system under two keys; taking it
        // over must take over every entry, or the container closes it a second time.
        [Test]
        public void ASystemTheContainerOwnsUnderTwoKeys_IsClosedOnce_AfterTheRunnerTakesItOver()
        {
            ClosingSystem.Closes = ClosingSystem.Disposals = 0;
            var module = ScriptableObject.CreateInstance<ContainerSystemsModule>();
            var entities = new Strada.Core.ECS.Core.EntityManager();
            try
            {
                module.Declare();
                var builder = new ContainerBuilder();
                builder.Register<ClosingSystem>();
                builder.RegisterFactory<IClosingSystemAlias>(c => c.Resolve<ClosingSystem>(), Lifetime.Singleton);
                var container = builder.Build();
                Assert.That(container.Resolve<IClosingSystemAlias>(), Is.SameAs(container.Resolve<ClosingSystem>()));
                var runner = new SystemRunner(entities, null, null, container);
                runner.AddSystemsFromConfig(module);
                runner.Initialize();

                runner.Dispose();
                container.Dispose();
                Assert.That(ClosingSystem.Closes, Is.EqualTo(1));
            }
            finally
            {
                entities.Dispose();
                Object.DestroyImmediate(module);
            }
        }

        [TestCase(Lifetime.Singleton)]
        [TestCase(Lifetime.Transient)]
        public void AnInspectorService_ReceivesItsInjectMembers(Lifetime lifetime)
        {
            var module = ScriptableObject.CreateInstance<InspectorServicesModule>();
            try
            {
                module.Declare(lifetime);
                var builder = new ContainerBuilder();
                using var bus = new EventBus();
                builder.RegisterInstance(bus);
                module.Install(new ModuleBuilder(builder));
                using var container = builder.Build();

                var service = (ScoreService)container.Resolve<IScoreService>();

                Assert.That(service.ExposedContainer, Is.Not.Null, "Base.Construct is an [Inject] method");
                Assert.That(service.ExposedBus, Is.SameAs(bus));
            }
            finally
            {
                Object.DestroyImmediate(module);
            }
        }

        [Test]
        public void ASystemTheRunnerCreates_ReceivesItsInjectMembers_Once()
        {
            var module = ScriptableObject.CreateInstance<InspectorSystemsModule>();
            var entities = new Strada.Core.ECS.Core.EntityManager();
            try
            {
                module.Declare();
                var clock = new Clock();
                var builder = new ContainerBuilder();
                builder.RegisterInstance(clock);
                using var container = builder.Build();
                var runner = new SystemRunner(entities, null, null, container);

                runner.AddSystemsFromConfig(module);
                runner.Initialize();

                var system = (InjectedSystem)runner.GetAllSystems()[0];
                Assert.That(system.Clock, Is.SameAs(clock));
                Assert.That(system.Injections, Is.EqualTo(1));
                runner.Dispose();
            }
            finally
            {
                entities.Dispose();
                Object.DestroyImmediate(module);
            }
        }
    }
}
