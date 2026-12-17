using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.Modules;
using Strada.Core.Patterns;
using Strada.Core.Patterns.Interfaces;

namespace Strada.Core.Tests.Tests.Runtime.Modules
{
    /// <summary>
    /// ED-03: a controller or service registered through a module resolved with every
    /// framework property null (Base.Construct is an [Inject] method nothing called) and
    /// nothing initialized, ticked or disposed it. The shapes below are exactly what the
    /// module generator now emits; the wiring is what a generated ModuleConfig does in
    /// Initialize(IServiceLocator) against the bootstrapper's PatternManager.
    /// </summary>
    [TestFixture]
    public class ModuleBuilderLifecycleTests
    {
        public interface IDemoService : IService { }

        public sealed class DemoService : Service, IDemoService
        {
            public bool Initialized;
            public bool Disposed;
            public EventBus Bus => EventBus;
            protected override void OnInitialize() => Initialized = true;
            protected override void OnDispose() => Disposed = true;
        }

        public sealed class DemoController : TickableController
        {
            [Inject] private IDemoService _service;

            public IDemoService Service => _service;
            public EventBus Bus => EventBus;
            public IContainer Owner => Container;
            public Strada.Core.ECS.World.World CurrentWorld => World;
            public Strada.Core.ECS.Core.EntityManager CurrentEntityManager => EntityManager;
            public bool Initialized;
            public bool Disposed;
            public int Ticks;

            protected override void OnInitialize() => Initialized = true;
            public override void Tick(float deltaTime) => Ticks++;
            protected override void OnDispose() => Disposed = true;
        }

        private EventBus _bus;
        private PatternManager _patterns;
        private IContainer _container;

        [SetUp]
        public void SetUp()
        {
            var containerBuilder = new ContainerBuilder();
            var modules = new ModuleBuilder(containerBuilder);

            // What GameBootstrapper.BuildContainer provides to every module.
            _bus = new EventBus();
            _patterns = new PatternManager();
            containerBuilder.RegisterInstance(_bus);
            containerBuilder.RegisterInstance(_patterns);

            // What a generated ModuleConfig.Configure does.
            modules.RegisterService<IDemoService, DemoService>();
            modules.RegisterController<DemoController>();

            _container = containerBuilder.Build();
        }

        [TearDown]
        public void TearDown()
        {
            _patterns.Dispose();
            _container.Dispose();
        }

        [Test]
        public void RegisteredController_ReceivesItsInjectedMembers()
        {
            var controller = _container.Resolve<DemoController>();

            Assert.That(controller.Service, Is.Not.Null, "[Inject] field must be filled");
            Assert.That(controller.Service, Is.SameAs(_container.Resolve<IDemoService>()));
            Assert.That(controller.Bus, Is.SameAs(_bus), "Base.Construct must have run");
            Assert.That(controller.Owner, Is.Not.Null);
        }

        [Test]
        public void RegisteredService_ReceivesItsInjectedMembers()
        {
            var service = (DemoService)_container.Resolve<IDemoService>();

            Assert.That(service.Bus, Is.SameAs(_bus));
        }

        [Test]
        public void GeneratedModuleConfigWiring_InitializesTicksAndDisposes()
        {
            var services = new ServiceLocator(_container);

            // What a generated ModuleConfig.Initialize(IServiceLocator) does.
            var patterns = services.Get<PatternManager>();
            patterns.RegisterService(services.Get<IDemoService>());
            patterns.RegisterController(services.Get<DemoController>());

            var controller = _container.Resolve<DemoController>();
            var service = (DemoService)_container.Resolve<IDemoService>();
            Assert.That(controller.Initialized, Is.False, "nothing runs before the bootstrapper's Phase 6");

            // Phase 6.
            patterns.Initialize();
            Assert.That(service.Initialized, Is.True);
            Assert.That(controller.Initialized, Is.True);

            patterns.Update(0.016f);
            patterns.Update(0.016f);
            Assert.That(controller.Ticks, Is.EqualTo(2));

            patterns.Dispose();
            Assert.That(controller.Disposed, Is.True);
            Assert.That(service.Disposed, Is.True);
        }

        [Test]
        public void PatternManager_InitializesOnce()
        {
            var controller = _container.Resolve<DemoController>();
            _patterns.RegisterController(controller);

            _patterns.Initialize();
            _patterns.Initialize();

            Assert.That(_patterns.IsInitialized, Is.True);
            Assert.That(controller.Initialized, Is.True);
        }

        public sealed class SelfInjecting : Controller
        {
            [Inject] private SelfInjecting _self;
        }

        public sealed class NeedsUnregistered : Controller, System.IDisposable
        {
            public static int Disposed;
            [Inject] private System.IO.Stream _nothingRegistersThis;
            public new void Dispose() { Disposed++; base.Dispose(); }
        }

        [Test]
        public void MemberInjection_ThatResolvesTheTypeItself_IsReportedAsACycle_NotAStackOverflow()
        {
            var builder = new ContainerBuilder();
            new ModuleBuilder(builder).RegisterController<SelfInjecting>();
            using var container = builder.Build();

            var ex = Assert.Throws<System.InvalidOperationException>(() => container.Resolve<SelfInjecting>());
            Assert.That(ex.Message, Does.Contain("Circular"));
        }

        public interface IPeer { }
        public sealed class Peer : IPeer { }

        public sealed class Bridged : Controller
        {
            [Inject] private IPeer _peer;
            public IPeer PeerValue => _peer;
        }

        [Test]
        public void MemberInjection_ResolvingTheSameTypeFromAnotherContainer_IsNotACycle()
        {
            // Container B registers Bridged; container A registers Bridged too, and its IPeer
            // factory resolves B's Bridged while A's is still being injected. Same type, two
            // registrations, no cycle.
            var bBuilder = new ContainerBuilder();
            bBuilder.RegisterInstance(new EventBus());
            bBuilder.RegisterInstance<IPeer>(new Peer());
            new ModuleBuilder(bBuilder).RegisterController<Bridged>();
            using var b = bBuilder.Build();

            var aBuilder = new ContainerBuilder();
            aBuilder.RegisterInstance(new EventBus());
            aBuilder.RegisterFactory<IPeer>(_ =>
            {
                // Resolving B's Bridged while A's Bridged is mid-injection: same type, another
                // registration. Must not be reported as a cycle.
                b.Resolve<Bridged>();
                return new Peer();
            }, Lifetime.Singleton);
            new ModuleBuilder(aBuilder).RegisterController<Bridged>();
            using var a = aBuilder.Build();

            Assert.DoesNotThrow(() => a.Resolve<Bridged>());
            Assert.That(b.Resolve<Bridged>().PeerValue, Is.InstanceOf<Peer>());
        }

        [Test]
        public void MemberInjection_ThatFails_DisposesTheHalfBuiltInstance()
        {
            NeedsUnregistered.Disposed = 0;
            var builder = new ContainerBuilder();
            new ModuleBuilder(builder).RegisterController<NeedsUnregistered>();
            using var container = builder.Build();

            Assert.Throws<System.InvalidOperationException>(() => container.Resolve<NeedsUnregistered>());
            Assert.That(NeedsUnregistered.Disposed, Is.EqualTo(1), "the constructed object never reached a caller; the container must release it");
        }

        [Test]
        public void ControllerFromAModule_SeesTheAmbientWorld()
        {
            // GameBootstrapper builds the container in Phase 2 and the World in Phase 3, so the
            // World is never a registration; Base.Construct falls back to World.Current.
            // World.Dispose clears World.Current when it is this world, so `using` restores the
            // ambient state for the next test.
            using var world = new Strada.Core.ECS.World.ECSBuilder().AsCurrent().Build();

            var controller = _container.Resolve<DemoController>();

            Assert.That(controller.CurrentWorld, Is.SameAs(world));
            Assert.That(controller.CurrentEntityManager, Is.SameAs(world.EntityManager));
        }

        [Test]
        public void PlainRegister_StillDoesNotInjectMembers()
        {
            // The opt-in is deliberate: Register<T>() keeps constructor-only construction.
            var builder = new ContainerBuilder();
            var modules = new ModuleBuilder(builder);
            builder.RegisterInstance(new EventBus());
            modules.Register<IDemoService, DemoService>();
            modules.Register<DemoController>();
            using var container = builder.Build();

            Assert.That(container.Resolve<DemoController>().Service, Is.Null);
        }
    }
}
