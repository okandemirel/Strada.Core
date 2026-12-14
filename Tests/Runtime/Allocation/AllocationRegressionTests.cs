using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Reactive;
using Strada.Core.Modules;
using Strada.Core.Sync;
using Strada.Core.Tests.Tests.Runtime.Performance;
using UnityEngine.TestTools.Constraints;
using UnityConstraints = UnityEngine.TestTools.Constraints;

namespace Strada.Core.Tests.Tests.Runtime.Allocation
{
    /// <summary>
    /// Steady-state allocation gates on the hot paths the correction plan touched. These run
    /// with the functional suite, not the benchmarks, so a fix that starts allocating per
    /// operation fails the ordinary test run. Measured with Unity's allocation callback
    /// (see <see cref="BenchmarkSink"/>), the only meter on this runtime that sees a managed
    /// allocation; each body is primed first so one-time growth is not counted.
    /// </summary>
    [TestFixture]
    public class AllocationRegressionTests
    {
        struct Position : IComponent { public float X; }
        struct Ping { public int Value; }
        struct Sig { public int Value; }
        struct Q : IQuery<int> { public int Value; }
        sealed class Scoped { }
        sealed class Dependency { }
        sealed class Consumer { public Consumer(Dependency d) { } }

        [Test]
        public void EntityManager_CreateAndDestroy_WithoutCallbacks_DoesNotAllocate()
        {
            using var em = new EntityManager();
            for (int i = 0; i < 64; i++) em.CreateEntity();
            void Body() { var e = em.CreateEntity(); em.AddComponent(e, new Position { X = 1 }); em.DestroyEntity(e); }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void EntityManager_DestroyWithReactiveWrapper_DoesNotAllocateInSteadyState()
        {
            // The re-entry guard is a HashSet: after its first growth, Add/Remove of an int
            // must not allocate, or every destroy with a reactive wrapper attached would.
            using var em = new EntityManager();
            using var rem = new ReactiveEntityManager(em);
            var storage = rem.GetReactiveStorage<Position>();
            storage.SubscribeOnRemove((i, c) => { });
            void Body() { var e = rem.CreateEntity(); rem.AddReactiveComponent(e, new Position()); rem.DestroyEntity(e); }
            BenchmarkSink.Prime(Body, 200);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void EventBus_PublishSendQuery_WithoutObserver_DoNotAllocate()
        {
            using var bus = new EventBus();
            bus.Subscribe<Ping>(_ => { });
            bus.RegisterSignalHandler<Sig>(_ => { });
            bus.RegisterQueryHandler<Q, int>(q => q.Value);
            void Body()
            {
                bus.Publish(new Ping { Value = 1 });
                bus.Send(new Sig { Value = 2 });
                BenchmarkSink.Consume(bus.Query<Q, int>(new Q { Value = 3 }));
            }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void EventBus_Observer_IsTheOnlyThingThatBoxes()
        {
            // The observer receives the payload as object, so it boxes by design — and only
            // while attached. This pins both halves: attached allocates, detached does not.
            using var bus = new EventBus();
            bus.Subscribe<Ping>(_ => { });
            void Body() => bus.Publish(new Ping { Value = 1 });
            BenchmarkSink.Prime(Body);
            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());

            bus.Observer = new NullObserver();
            BenchmarkSink.Prime(Body);
            Assert.That(Body, UnityConstraints.Is.AllocatingGCMemory(), "boxing the payload for the observer is expected while it is attached");

            bus.Observer = null;
            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        sealed class NullObserver : IMessageObserver
        {
            public void OnEvent(System.Type eventType, object payload, int subscriberCount) { }
            public void OnSignal(System.Type signalType, object payload, bool handled) { }
            public void OnQuery(System.Type queryType, object payload, double milliseconds, bool handled) { }
        }

        [Test]
        public void ReactiveChain_Propagation_DoesNotAllocate()
        {
            var src = new ReactiveProperty<int>(0);
            var mapped = src.Select(x => x * 2).Where(x => x >= 0);
            int seen = 0;
            var token = mapped.Subscribe(v => seen = v);
            int n = 0;
            void Body() { src.Value = ++n; }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            token.Dispose();
            mapped.Dispose();
        }

        [Test]
        public void ContainerScope_ScopedResolveAfterTheFirst_DoesNotAllocate()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>(Lifetime.Scoped);
            builder.Register<Consumer>(Lifetime.Scoped);
            builder.Register<Scoped>(Lifetime.Scoped);
            using var container = builder.Build();
            using var scope = container.CreateScope();
            scope.Resolve<Consumer>();
            scope.Resolve<Scoped>();
            void Body() { BenchmarkSink.Consume(scope.Resolve<Consumer>()); BenchmarkSink.Consume(scope.Resolve<Scoped>()); }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void ComponentStorage_SyncAccess_WithNoPendingJob_DoesNotAllocate()
        {
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Position { X = 1 });
            void Body() { ref var p = ref em.GetComponentRef<Position>(e); p.X += 1; BenchmarkSink.Consume((long)p.X); }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        // --- Review round 1 #8, round 2 #4: an Inspector transient pays nothing for the registration path ---

        public interface IInjected { }
        public sealed class Injectable { }

        public sealed class InjectedByMethod : IInjected
        {
            public Injectable Dependency;
            [Strada.Core.DI.Attributes.Inject] public void Construct(Injectable dependency) => Dependency = dependency;
            [Strada.Core.DI.Attributes.Inject] public Injectable ByProperty { get; private set; }
            [Strada.Core.DI.Attributes.Inject] private Injectable _byField;
            public bool AllInjected => Dependency != null && ByProperty != null && _byField != null;
        }

        public interface IPlain { }
        public sealed class Plain : IPlain { }

        public sealed class InspectorTransientsModule : Strada.Core.Modules.ModuleConfig
        {
            public void Declare()
            {
                _services.Add(new ServiceEntry(typeof(IInjected), typeof(InjectedByMethod), Lifetime.Transient));
                _services.Add(new ServiceEntry(typeof(IPlain), typeof(Plain), Lifetime.Transient));
            }
        }

        // Allocations made by body on this thread, counted the way Is.AllocatingGCMemory counts them.
        private static int CountAllocations(System.Action body)
        {
            var recorder = UnityEngine.Profiling.Recorder.Get("GC.Alloc");
            recorder.enabled = false;
            recorder.FilterToCurrentThread();
            recorder.enabled = true;
            try { body(); }
            finally { recorder.enabled = false; }
            int count = recorder.sampleBlockCount;
            recorder.CollectFromAllThreads();
            return count;
        }

        [Test]
        public void AnInspectorTransient_AllocatesOnlyWhatItsObjectAndItsInjectionCost()
        {
            var module = UnityEngine.ScriptableObject.CreateInstance<InspectorTransientsModule>();
            try
            {
                module.Declare();
                var builder = new ContainerBuilder();
                builder.Register<Injectable>();
                module.Install(new Strada.Core.Modules.ModuleBuilder(builder));
                using var container = builder.Build();

                const int resolves = 16;
                void Plain() { for (int i = 0; i < resolves; i++) BenchmarkSink.Consume(container.Resolve<IPlain>()); }
                void Injected() { for (int i = 0; i < resolves; i++) BenchmarkSink.Consume(container.Resolve<IInjected>()); }
                // The same object and the same reflection injection RegisterService runs at
                // 4f6872f, done by hand: what member injection costs on its own.
                void ByHand()
                {
                    for (int i = 0; i < resolves; i++)
                    {
                        var target = new InjectedByMethod();
                        InjectionProcessor.Inject(target, container);
                        BenchmarkSink.Consume(target);
                    }
                }
                BenchmarkSink.Prime(Plain);
                BenchmarkSink.Prime(Injected);
                BenchmarkSink.Prime(ByHand);

                Assert.That(((InjectedByMethod)container.Resolve<IInjected>()).AllInjected, NUnit.Framework.Is.True, "every [Inject] member was filled");
                Assert.That(CountAllocations(Plain), NUnit.Framework.Is.EqualTo(resolves),
                    "a type with no [Inject] member: one object per resolve, nothing else");
                Assert.That(CountAllocations(Injected), NUnit.Framework.Is.EqualTo(CountAllocations(ByHand)),
                    "a type with [Inject] members: the registration adds nothing to the injection itself");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(module);
            }
        }
    }
}
