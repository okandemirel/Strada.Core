using System;
using System.Collections;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Systems;
using Strada.Core.ECS.World;
using Strada.Core.Modules;
using Strada.Core.Patterns;
using Strada.Core.Patterns.Interfaces;
using Strada.Core.Services;
using Strada.Core.Sync;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Bootstrap
{
    /// <summary>
    /// A game set up the documented way with the real <see cref="GameBootstrapper"/>.
    ///   M01-01: IEventBus, EntityManager, World and IServiceLocator were never registered.
    ///   M01-05: teardown disposed the World (and its bus) before the container's singletons.
    ///   M01-02: the static accessors were null during module, system and pattern init.
    ///   M01-03: controllers/services registered by a hand-written module never ran.
    ///   M04-03: systems in UpdatePhase.Initialization were initialized but never updated.
    /// </summary>
    public partial class GameBootstrapperStateTests
    {
        // --- M01-01: framework services are injectable -------------------------------------------

        public sealed class NeedsFrameworkServices
        {
            public static NeedsFrameworkServices Last;
            public readonly IEventBus Bus;
            public readonly EntityManager Entities;
            public readonly Strada.Core.ECS.World.World World;
            public readonly IServiceLocator Services;

            public NeedsFrameworkServices(IEventBus bus, EntityManager entities, Strada.Core.ECS.World.World world, IServiceLocator services)
            {
                Bus = bus;
                Entities = entities;
                World = world;
                Services = services;
                Last = this;
            }
        }

        public class FrameworkServicesModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.Register<NeedsFrameworkServices>();
            public override void Initialize(IServiceLocator services) => services.Get<NeedsFrameworkServices>();
        }

        [UnityTest]
        public IEnumerator FrameworkServices_AreInjectableByTheirDocumentedTypes()
        {
            NeedsFrameworkServices.Last = null;
            var b = Bootstrap(async: true, Module<FrameworkServicesModule>(0));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready), "a service taking IEventBus/EntityManager/World/IServiceLocator must build");
            var s = NeedsFrameworkServices.Last;
            Assert.That(s, Is.Not.Null);
            Assert.That(s.World, Is.SameAs(GameBootstrapper.World));
            Assert.That(s.Bus, Is.SameAs(GameBootstrapper.World.EventBus), "one bus: the World's and the injected one");
            Assert.That(s.Entities, Is.SameAs(GameBootstrapper.World.EntityManager));
            Assert.That(s.Services, Is.SameAs(GameBootstrapper.Services));
            Assert.That(GameBootstrapper.Container.Resolve<EventBus>(), Is.SameAs(s.Bus), "the concrete key still resolves the same bus");
        }

        public sealed class ProbeView : View { }

        public sealed class ProbeMediator : EntityMediator<ProbeView>
        {
            public EntityManager ExposedEntities => Entities;
            public IEventBus ExposedBus => EventBus;
            protected override void OnBind() { }
            protected override void OnUnbind() { }
        }

        [UnityTest]
        public IEnumerator EntityMediator_InitializedFromTheBootstrapContainer_GetsItsDependencies()
        {
            var b = Bootstrap(async: true, Module<ServiceModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            using var mediator = new ProbeMediator();
            mediator.Initialize(GameBootstrapper.Container);

            Assert.That(mediator.ExposedEntities, Is.SameAs(GameBootstrapper.World.EntityManager));
            Assert.That(mediator.ExposedBus, Is.SameAs(GameBootstrapper.World.EventBus));
        }

        // --- M01-05: the container's singletons are disposed while the framework is alive -------

        public struct ShuttingDown { }

        public sealed class PublishesOnDispose : IDisposable
        {
            public static bool PublishedOnDispose;
            public static bool Disposed;
            private readonly IEventBus _bus;
            public PublishesOnDispose(EventBus bus) => _bus = bus;
            public void Dispose()
            {
                Disposed = true;
                _bus.Publish(new ShuttingDown());
                PublishedOnDispose = true;
            }
        }

        public class PublishOnDisposeModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.Register<PublishesOnDispose>();
            public override void Initialize(IServiceLocator services) => services.Get<PublishesOnDispose>();
        }

        [UnityTest]
        public IEnumerator Teardown_DisposesContainerSingletons_BeforeTheBusTheyUse()
        {
            PublishesOnDispose.PublishedOnDispose = false;
            PublishesOnDispose.Disposed = false;
            var b = Bootstrap(async: true, Module<PublishOnDisposeModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            UnityEngine.Object.DestroyImmediate(_go);

            Assert.That(PublishesOnDispose.Disposed, Is.True);
            Assert.That(PublishesOnDispose.PublishedOnDispose, Is.True,
                "a singleton's Dispose must find the bus alive; it used to throw ObjectDisposedException");
        }

        // --- M01-02: the static accessors exist during init ---------------------------------------

        public sealed class StaticsProbeSystem : ISystem
        {
            public static bool SawContainer, SawServices, SawWorld, SawSystems;
            public static TrackedService Resolved;
            public void Initialize()
            {
                SawContainer = GameBootstrapper.Container != null;
                SawServices = GameBootstrapper.Services != null;
                SawWorld = GameBootstrapper.World != null;
                SawSystems = GameBootstrapper.Systems != null;
                // The documented ECS.md pattern.
                Resolved = GameBootstrapper.Services.Get<TrackedService>();
            }
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        public class StaticsModule : ModuleConfig
        {
            public static bool SawServicesInInitialize;
            public void Declare() => _systems.Add(new SystemEntry(typeof(StaticsProbeSystem)));
            protected override void Configure(IModuleBuilder builder) => builder.Register<TrackedService>();
            public override void Initialize(IServiceLocator services) =>
                SawServicesInInitialize = GameBootstrapper.Services != null && GameBootstrapper.World != null;
        }

        [UnityTest]
        public IEnumerator StaticAccessors_AreAvailable_DuringModuleAndSystemInitialization()
        {
            StaticsProbeSystem.SawContainer = StaticsProbeSystem.SawServices = false;
            StaticsProbeSystem.SawWorld = StaticsProbeSystem.SawSystems = false;
            StaticsProbeSystem.Resolved = null;
            StaticsModule.SawServicesInInitialize = false;
            var module = Module<StaticsModule>(0);
            module.Declare();
            var b = Bootstrap(async: true, module);
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready), "the documented OnInitialize pattern must not degrade the bootstrap");
            Assert.That(StaticsModule.SawServicesInInitialize, Is.True);
            Assert.That(StaticsProbeSystem.SawContainer, Is.True);
            Assert.That(StaticsProbeSystem.SawServices, Is.True);
            Assert.That(StaticsProbeSystem.SawWorld, Is.True);
            Assert.That(StaticsProbeSystem.SawSystems, Is.True);
            Assert.That(StaticsProbeSystem.Resolved, Is.Not.Null);
        }

        // --- M01-03: hand-written modules' controllers and services run --------------------------

        public sealed class HandWrittenController : TickableController
        {
            public static int Initialized, Ticks;
            protected override void OnInitialize() => Initialized++;
            public override void Tick(float deltaTime) => Ticks++;
        }

        public sealed class HandWrittenService : TickableService
        {
            public static int Initialized, Ticks;
            protected override void OnInitialize() => Initialized++;
            public override void Tick(float deltaTime) => Ticks++;
        }

        /// <summary>Exactly the Migration-LegacyModules.md shape: register, never hand off.</summary>
        public class HandWrittenPatternModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder)
            {
                builder.RegisterService<HandWrittenService>();
                builder.RegisterController<HandWrittenController>();
            }
        }

        public sealed class GeneratedStyleController : Controller
        {
            public static int Initialized;
            protected override void OnInitialize() => Initialized++;
        }

        /// <summary>What the module generator emits: it hands its controller over itself.</summary>
        public class GeneratedStylePatternModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterController<GeneratedStyleController>();
            public override void Initialize(IServiceLocator services)
            {
                var patterns = services.Get<PatternManager>();
                patterns.RegisterController(services.Get<GeneratedStyleController>());
            }
        }

        [UnityTest]
        public IEnumerator HandWrittenModule_ControllersAndServices_AreInitializedAndTicked()
        {
            HandWrittenController.Initialized = HandWrittenController.Ticks = 0;
            HandWrittenService.Initialized = HandWrittenService.Ticks = 0;
            var b = Bootstrap(async: true, Module<HandWrittenPatternModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            yield return null;
            yield return null;

            Assert.That(HandWrittenService.Initialized, Is.EqualTo(1));
            Assert.That(HandWrittenController.Initialized, Is.EqualTo(1));
            Assert.That(HandWrittenController.Ticks, Is.GreaterThan(0));
            Assert.That(HandWrittenService.Ticks, Is.GreaterThan(0));
        }

        [UnityTest]
        public IEnumerator GeneratedModule_ThatHandsOffItself_IsNotEnrolledTwice()
        {
            GeneratedStyleController.Initialized = 0;
            HandWrittenController.Initialized = 0;
            var b = Bootstrap(async: true, Module<GeneratedStylePatternModule>(0), Module<HandWrittenPatternModule>(1));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready), "a generated module's own hand-off must not collide with enrolment");
            Assert.That(GeneratedStyleController.Initialized, Is.EqualTo(1));
            Assert.That(HandWrittenController.Initialized, Is.EqualTo(1));
            Assert.That(GameBootstrapper.Container.Resolve<PatternManager>().ControllerCount, Is.EqualTo(2));
        }

        // --- M04-03: UpdatePhase.Initialization is ticked -----------------------------------------

        private static readonly System.Collections.Generic.List<string> PhaseLog = new System.Collections.Generic.List<string>();

        public sealed class InitializationPhaseSystem : ISystem
        {
            public static int Updates;
            public void Initialize() { }
            public void Update(float deltaTime) { Updates++; PhaseLog.Add("Initialization"); }
            public void Dispose() { }
        }

        public sealed class UpdatePhaseSystem : ISystem
        {
            public void Initialize() { }
            public void Update(float deltaTime) => PhaseLog.Add("Update");
            public void Dispose() { }
        }

        public class InitializationPhaseModule : ModuleConfig
        {
            public void Declare()
            {
                // Declared Update first, so the order observed is the phase order, not the list's.
                _systems.Add(new SystemEntry(typeof(UpdatePhaseSystem), UpdatePhase.Update));
                _systems.Add(new SystemEntry(typeof(InitializationPhaseSystem), UpdatePhase.Initialization));
            }
        }

        [UnityTest]
        public IEnumerator InitializationPhaseSystems_AreUpdatedOncePerFrame_BeforeUpdate()
        {
            InitializationPhaseSystem.Updates = 0;
            var module = Module<InitializationPhaseModule>(0);
            module.Declare();
            var b = Bootstrap(async: true, module);
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            yield return null;

            for (int frame = 0; frame < 2; frame++)
            {
                int before = InitializationPhaseSystem.Updates;
                PhaseLog.Clear();
                yield return null;
                Assert.That(InitializationPhaseSystem.Updates - before, Is.EqualTo(1), $"frame {frame}: exactly one update");
                Assert.That(PhaseLog, Is.EqualTo(new[] { "Initialization", "Update" }), $"frame {frame}: phase order");
            }
        }

        // --- Faz 1 review: one disposal owner per instance ---------------------------------------

        public sealed class DisposeOnceService : IService, IDisposable
        {
            public static int Disposals;
            public void Initialize() { }
            public void Dispose()
            {
                if (++Disposals > 1) throw new InvalidOperationException("second DisposeOnceService.Dispose()");
            }
        }

        public sealed class HandedOffDisposeOnceService : IService, IDisposable
        {
            public static int Disposals;
            public void Initialize() { }
            public void Dispose()
            {
                if (++Disposals > 1) throw new InvalidOperationException("second HandedOffDisposeOnceService.Dispose()");
            }
        }

        public sealed class DisposeOnceSystem : ISystem
        {
            public static int Disposals;
            public void Initialize() { }
            public void Update(float deltaTime) { }
            public void Dispose()
            {
                if (++Disposals > 1) throw new InvalidOperationException("second DisposeOnceSystem.Dispose()");
            }
        }

        public class DisposeOwnershipModule : ModuleConfig
        {
            public void Declare() => _systems.Add(new SystemEntry(typeof(DisposeOnceSystem)));
            protected override void Configure(IModuleBuilder builder)
            {
                builder.RegisterService<DisposeOnceService>();
                builder.RegisterService<HandedOffDisposeOnceService>();
                builder.Register<DisposeOnceSystem>();
            }
            public override void Initialize(IServiceLocator services) =>
                services.Get<PatternManager>().RegisterService(services.Get<HandedOffDisposeOnceService>());
        }

        [UnityTest]
        public IEnumerator ContainerCreatedComponents_AreDisposedOnce()
        {
            DisposeOnceService.Disposals = HandedOffDisposeOnceService.Disposals = DisposeOnceSystem.Disposals = 0;
            var module = Module<DisposeOwnershipModule>(0);
            module.Declare();
            var b = Bootstrap(async: true, module);
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            UnityEngine.Object.DestroyImmediate(_go);

            Assert.That(DisposeOnceService.Disposals, Is.EqualTo(1), "enrolled service: disposed once, by the PatternManager");
            Assert.That(HandedOffDisposeOnceService.Disposals, Is.EqualTo(1), "a generated-style hand-off: disposed once");
            Assert.That(DisposeOnceSystem.Disposals, Is.EqualTo(1), "a system the container built: disposed once, by the SystemRunner");
        }

        // --- Faz 1 review: enrolment follows the surviving registration --------------------------

        public interface IReplaced { }
        public sealed class ReplacedService : Service, IReplaced
        {
            public static int Initialized;
            protected override void OnInitialize() => Initialized++;
        }
        public sealed class ScopedReplacement : IReplaced { }

        public class ReplacedRegistrationModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder)
            {
                builder.RegisterService<IReplaced, ReplacedService>();
                builder.Register<IReplaced, ScopedReplacement>(Lifetime.Scoped);
            }
        }

        [UnityTest]
        public IEnumerator AReplacedPatternRegistration_IsNotEnrolled()
        {
            ReplacedService.Initialized = 0;
            var b = Bootstrap(async: true, Module<ReplacedRegistrationModule>(0));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready), "the scoped replacement must not be resolved from the root");
            Assert.That(ReplacedService.Initialized, Is.EqualTo(0));
        }

        // --- Faz 1 review: dedupe by reference --------------------------------------------------

        public interface IEqualA { }
        public interface IEqualB { }
        public sealed class AlwaysEqualService : Service, IEqualA, IEqualB
        {
            public static readonly System.Collections.Generic.List<AlwaysEqualService> Instances = new System.Collections.Generic.List<AlwaysEqualService>();
            public bool Initialized;
            public AlwaysEqualService() => Instances.Add(this);
            protected override void OnInitialize() => Initialized = true;
            public override bool Equals(object obj) => obj is AlwaysEqualService;
            public override int GetHashCode() => 0;
        }

        public class TwoKeysModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder)
            {
                builder.RegisterService<IEqualA, AlwaysEqualService>();
                builder.RegisterService<IEqualB, AlwaysEqualService>();
            }
        }

        [UnityTest]
        public IEnumerator DistinctButEqualInstances_AreBothEnrolled()
        {
            AlwaysEqualService.Instances.Clear();
            var b = Bootstrap(async: true, Module<TwoKeysModule>(0));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(AlwaysEqualService.Instances, Has.Count.EqualTo(2));
            Assert.That(AlwaysEqualService.Instances[0].Initialized && AlwaysEqualService.Instances[1].Initialized, Is.True);
        }

        // --- Faz 1 review: module order holds across both enrolment paths -------------------------

        public sealed class EarlierModuleService : Service
        {
            public static bool Initialized;
            protected override void OnInitialize() => Initialized = true;
        }

        public sealed class LaterHandedOffService : Service
        {
            public static bool SawEarlierInitialized;
            protected override void OnInitialize() => SawEarlierInitialized = EarlierModuleService.Initialized;
        }

        public class EarlierHandWrittenModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterService<EarlierModuleService>();
        }

        public class LaterGeneratedStyleModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterService<LaterHandedOffService>();
            public override void Initialize(IServiceLocator services) =>
                services.Get<PatternManager>().RegisterService(services.Get<LaterHandedOffService>());
        }

        [UnityTest]
        public IEnumerator ModuleOrder_DecidesInitializationOrder_WhicheverWayAComponentWasEnrolled()
        {
            EarlierModuleService.Initialized = false;
            LaterHandedOffService.SawEarlierInitialized = false;
            var b = Bootstrap(async: true, Module<EarlierHandWrittenModule>(0), Module<LaterGeneratedStyleModule>(1));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(LaterHandedOffService.SawEarlierInitialized, Is.True,
                "the earlier module's service initializes first, though the later module handed its own over sooner");
        }

        // --- Faz 1 final pass: cleanup runs while its dependencies are alive (B1) ----------------

        /// <summary>A plain container singleton a component caches and still uses in its cleanup.</summary>
        public sealed class CachedDependency : IDisposable
        {
            public bool Disposed;
            public void Dispose() => Disposed = true;
        }

        public sealed class CleanupProbe
        {
            public bool Disposed;
            public bool DependencyAlive;
            public bool ResolveWorked;
        }

        public static readonly CleanupProbe ControllerCleanup = new CleanupProbe();
        public static readonly CleanupProbe SystemCleanup = new CleanupProbe();

        static void ProbeCleanup(CleanupProbe probe, CachedDependency dependency, Func<TimerService> resolveTimer)
        {
            probe.Disposed = true;
            probe.DependencyAlive = dependency != null && !dependency.Disposed;
            try { probe.ResolveWorked = resolveTimer() != null; }
            catch (ObjectDisposedException) { probe.ResolveWorked = false; }
        }

        public sealed class CleanupController : Controller
        {
            CachedDependency _dependency;
            protected override void OnInitialize() => _dependency = Resolve<CachedDependency>();
            protected override void OnDispose() => ProbeCleanup(ControllerCleanup, _dependency, Resolve<TimerService>);
        }

        public sealed class CleanupSystem : SystemBase
        {
            readonly IContainer _container;
            CachedDependency _dependency;
            public CleanupSystem(IContainer container) => _container = container;
            protected override void OnInitialize() => _dependency = _container.Resolve<CachedDependency>();
            protected override void OnUpdate(float deltaTime) { }
            protected override void OnDispose() => ProbeCleanup(SystemCleanup, _dependency, _container.Resolve<TimerService>);
        }

        public class CleanupModule : ModuleConfig
        {
            public void Declare() => _systems.Add(new SystemEntry(typeof(CleanupSystem)));
            protected override void Configure(IModuleBuilder builder)
            {
                builder.Register<CachedDependency>();
                builder.RegisterController<CleanupController>();
                builder.Register<CleanupSystem>();
            }
            // Generated-style: the module hands its own controller over.
            public override void Initialize(IServiceLocator services) =>
                services.Get<PatternManager>().RegisterController(services.Get<CleanupController>());
        }

        [UnityTest]
        public IEnumerator ContainerCreatedComponents_CleanUpWhileTheirDependenciesAreAlive()
        {
            foreach (var probe in new[] { ControllerCleanup, SystemCleanup })
                probe.Disposed = probe.DependencyAlive = probe.ResolveWorked = false;
            var module = Module<CleanupModule>(0);
            module.Declare();
            var b = Bootstrap(async: true, module);
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            UnityEngine.Object.DestroyImmediate(_go);

            foreach (var (name, probe) in new[] { ("controller", ControllerCleanup), ("system", SystemCleanup) })
            {
                Assert.That(probe.Disposed, Is.True, $"{name}: OnDispose ran");
                Assert.That(probe.DependencyAlive, Is.True, $"{name}: the singleton it cached is not disposed yet");
                Assert.That(probe.ResolveWorked, Is.True, $"{name}: the container still resolves in OnDispose");
            }
        }

        // --- Faz 1 final pass: an explicit hand-off keeps its module's place (B2) ---------------

        public sealed class PlainRegisteredEarlierService : Service
        {
            public static bool Initialized;
            protected override void OnInitialize() => Initialized = true;
        }

        public sealed class LaterServiceNeedingEarlier : Service
        {
            public static bool SawEarlierInitialized;
            protected override void OnInitialize() => SawEarlierInitialized = PlainRegisteredEarlierService.Initialized;
        }

        public class EarlierExplicitHandOffModule : ModuleConfig
        {
            // A plain registration, handed to the PatternManager by hand.
            protected override void Configure(IModuleBuilder builder) => builder.Register<PlainRegisteredEarlierService>();
            public override void Initialize(IServiceLocator services) =>
                services.Get<PatternManager>().RegisterService(services.Get<PlainRegisteredEarlierService>());
        }

        public class LaterRegisterServiceModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterService<LaterServiceNeedingEarlier>();
            public override void Initialize(IServiceLocator services) =>
                services.Get<PatternManager>().RegisterService(services.Get<LaterServiceNeedingEarlier>());
        }

        [UnityTest]
        public IEnumerator AnEarlierModulesExplicitHandOff_InitializesBeforeALaterModulesService()
        {
            PlainRegisteredEarlierService.Initialized = false;
            LaterServiceNeedingEarlier.SawEarlierInitialized = false;
            var b = Bootstrap(async: true, Module<EarlierExplicitHandOffModule>(0), Module<LaterRegisterServiceModule>(1));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(LaterServiceNeedingEarlier.SawEarlierInitialized, Is.True,
                "module order: the earlier module's hand-off initializes first");
        }
    }
}
