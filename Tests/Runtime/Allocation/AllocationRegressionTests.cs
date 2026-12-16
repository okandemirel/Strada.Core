using System;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Strada.Core.ECS.Query;
using Strada.Core.ECS.Reactive;
using Strada.Core.Modules;
using Strada.Core.ECS.Systems;
using Strada.Core.Pooling;
using Strada.Core.Services;
using Strada.Core.Sync;
using Strada.Core.Tests.Tests.Runtime.Performance;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Profiling;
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
    [Category("NoAlloc")]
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

        // --- A runtime without compiled dynamic code (IL2CPP): reflection is the steady state ---

        public sealed class ReflectedLeaf { }
        public sealed class ReflectedMiddle { public ReflectedMiddle(ReflectedLeaf leaf) { } }
        public sealed class ReflectedTop { public ReflectedTop(ReflectedMiddle middle, ReflectedLeaf leaf) { } }
        public sealed class ReflectedScopeLocal { public ReflectedScopeLocal(ReflectedLeaf leaf) { } }

        [Test]
        public void WithoutCompiledDynamicCode_ATransientResolve_AllocatesWhatReflectionItselfDoes()
        {
            // Where nothing is compiled, every resolve goes through ConstructorInfo.Invoke for
            // good. The container's own part of that must cost nothing: the resolve allocates
            // what the same constructor calls do by hand with argument arrays made once, i.e.
            // the objects (plus whatever Invoke itself allocates on this runtime), and no
            // argument array per object.
            var plan = typeof(Container).GetNestedType("ConstructorPlan", System.Reflection.BindingFlags.NonPublic);
            var simulate = plan.GetField("SimulateNoDynamicCodeForTests", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            simulate.SetValue(null, true);
            // These types are registered with a plain Register<T>, so the generator gave them a
            // constructor call that replaces ConstructorInfo.Invoke (Faz 12). This test is about
            // the reflection path, which a type the generator skips still takes: the generated
            // calls are cleared for its duration. The generated path has its own test below.
            GeneratedCalls("Reset");
            try
            {
                var builder = new ContainerBuilder();
                builder.Register<ReflectedLeaf>(Lifetime.Transient);
                builder.Register<ReflectedMiddle>(Lifetime.Transient);
                builder.Register<ReflectedTop>(Lifetime.Transient);
                using var container = builder.Build();
                using var scope = container.CreateScope(s => s.Register<ReflectedScopeLocal>(Lifetime.Transient));

                const int resolves = 16;
                var top = typeof(ReflectedTop).GetConstructors()[0];
                var middle = typeof(ReflectedMiddle).GetConstructors()[0];
                var leaf = typeof(ReflectedLeaf).GetConstructors()[0];
                var local = typeof(ReflectedScopeLocal).GetConstructors()[0];
                var topArgs = new object[2];
                var middleArgs = new object[1];
                var localArgs = new object[1];
                void Resolved() { for (int i = 0; i < resolves; i++) BenchmarkSink.Consume(container.Resolve<ReflectedTop>()); }
                void ByHand()
                {
                    for (int i = 0; i < resolves; i++)
                    {
                        middleArgs[0] = leaf.Invoke(null);
                        topArgs[0] = middle.Invoke(middleArgs);
                        topArgs[1] = leaf.Invoke(null);
                        BenchmarkSink.Consume(top.Invoke(topArgs));
                    }
                }
                void ScopeResolved() { for (int i = 0; i < resolves; i++) BenchmarkSink.Consume(scope.Resolve<ReflectedScopeLocal>()); }
                void ScopeByHand()
                {
                    for (int i = 0; i < resolves; i++)
                    {
                        localArgs[0] = leaf.Invoke(null);
                        BenchmarkSink.Consume(local.Invoke(localArgs));
                    }
                }
                BenchmarkSink.Prime(Resolved);
                BenchmarkSink.Prime(ByHand);
                BenchmarkSink.Prime(ScopeResolved);
                BenchmarkSink.Prime(ScopeByHand);

                // A release player's recorder sees nothing: there this gate cannot judge.
                if (CountAllocations(ByHand) < 4 * resolves)
                    Assert.Ignore("the GC.Alloc recorder does not see allocations on this runtime");
                Assert.That(CountAllocations(Resolved), NUnit.Framework.Is.EqualTo(CountAllocations(ByHand)),
                    "a container resolve on reflection: the objects and nothing per call besides");
                Assert.That(CountAllocations(ScopeResolved), NUnit.Framework.Is.EqualTo(CountAllocations(ScopeByHand)),
                    "a scope registration on reflection: the same");
            }
            finally
            {
                simulate.SetValue(null, false);
                GeneratedCalls("Initialize");
            }
        }

        // The constructor calls the generator emitted for this assembly's plain registrations.
        private static void GeneratedCalls(string method)
        {
            var generated = System.Linq.Enumerable.Single(typeof(AllocationRegressionTests).Assembly.GetTypes(),
                t => t.Namespace != null && t.Namespace.StartsWith("StradaGeneratedConstructors_", StringComparison.Ordinal) && t.Name == "Calls");
            generated.GetMethod(method, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, null);
        }

        [Test]
        public void WithoutCompiledDynamicCode_AGeneratedConstructorCall_AllocatesOnlyTheObjects()
        {
            // The same graph on the path an IL2CPP player takes for a plainly registered type:
            // the generated constructor call, fed the container's reused argument array. Nothing
            // but the objects themselves, not even what ConstructorInfo.Invoke allocates.
            var plan = typeof(Container).GetNestedType("ConstructorPlan", System.Reflection.BindingFlags.NonPublic);
            var simulate = plan.GetField("SimulateNoDynamicCodeForTests", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            simulate.SetValue(null, true);
            GeneratedCalls("Initialize");
            try
            {
                var builder = new ContainerBuilder();
                builder.Register<ReflectedLeaf>(Lifetime.Transient);
                builder.Register<ReflectedMiddle>(Lifetime.Transient);
                builder.Register<ReflectedTop>(Lifetime.Transient);
                using var container = builder.Build();
                using var scope = container.CreateScope(s => s.Register<ReflectedScopeLocal>(Lifetime.Transient));
                Assert.That(plan.GetProperty("Generated", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        .GetValue(plan.GetMethod("For", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static).Invoke(null, new object[] { typeof(ReflectedTop) })),
                    NUnit.Framework.Is.Not.Null, "precondition: ReflectedTop has a generated constructor call");

                const int resolves = 16;
                void Resolved() { for (int i = 0; i < resolves; i++) BenchmarkSink.Consume(container.Resolve<ReflectedTop>()); }
                void ScopeResolved() { for (int i = 0; i < resolves; i++) BenchmarkSink.Consume(scope.Resolve<ReflectedScopeLocal>()); }
                BenchmarkSink.Prime(Resolved);
                BenchmarkSink.Prime(ScopeResolved);

                int resolved = CountAllocations(Resolved);
                if (resolved == 0)
                    Assert.Ignore("the GC.Alloc recorder does not see allocations on this runtime");
                Assert.That(resolved, NUnit.Framework.Is.EqualTo(4 * resolves), "four objects per resolve and nothing else");
                Assert.That(CountAllocations(ScopeResolved), NUnit.Framework.Is.EqualTo(2 * resolves), "two objects per scope resolve and nothing else");
            }
            finally { simulate.SetValue(null, false); }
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

        // ---------------------------------------------------------------------------------
        // Faz 2 (M09-05): the hot paths Benchmarks.md promises at 0 bytes, each gated here.
        // ---------------------------------------------------------------------------------

        struct Velocity : IComponent { public float X; }
        enum Stance { Idle, Moving }
        struct Health : IComponent { public float Current; public int Ticks; public Stance Stance; }
        struct A1 : IComponent { public int V; }
        struct A2 : IComponent { public int V; }
        struct A3 : IComponent { public int V; }
        struct A4 : IComponent { public int V; }
        struct A5 : IComponent { public int V; }
        struct A6 : IComponent { public int V; }
        struct A7 : IComponent { public int V; }
        struct A8 : IComponent { public int V; }
        struct A9 : IComponent { public int V; }

        /// <summary>
        /// Number of GC allocations <paramref name="body"/> makes, read from the same
        /// "GC.Alloc" recorder <c>Is.Not.AllocatingGCMemory()</c> uses. A count, not bytes:
        /// for a path that must allocate its own object (a scope) this bounds HOW MANY
        /// allocations it makes, which is what an O(registrations) array or a WeakReference
        /// would add to.
        /// </summary>
        static int CountGcAllocations(Action body)
        {
            var recorder = Recorder.Get("GC.Alloc");
            recorder.enabled = false;
            recorder.FilterToCurrentThread();
            recorder.enabled = true;
            try { body(); }
            finally
            {
                recorder.enabled = false;
                recorder.CollectFromAllThreads();
            }
            return recorder.sampleBlockCount;
        }

        // --- 2.1 bindings ----------------------------------------------------------------

        [Test]
        public void ComponentBinding_Sync_ValueTypeProperty_DoesNotAllocate()
        {
            // M03-11: Equals(_lastValue, newValue) bound to object.Equals(object, object) and
            // boxed both values on every Sync, changed or not.
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Health { Current = 1, Ticks = 1 });
            var asFloat = new ComponentBinding<Health, float>(em, e, c => c.Current, v => BenchmarkSink.Consume((long)v));
            var asInt = new ComponentBinding<Health, int>(em, e, c => c.Ticks, v => BenchmarkSink.Consume(v));
            var asEnum = new ComponentBinding<Health, Stance>(em, e, c => c.Stance, v => BenchmarkSink.Consume((long)v));
            int n = 0;
            void Unchanged() { asFloat.Sync(); asInt.Sync(); asEnum.Sync(); }
            void Changed() { n++; em.SetComponent(e, new Health { Current = n, Ticks = n, Stance = (Stance)(n & 1) }); asFloat.Sync(); asInt.Sync(); asEnum.Sync(); }
            BenchmarkSink.Prime(Unchanged);
            BenchmarkSink.Prime(Changed);

            Assert.That(Unchanged, UnityConstraints.Is.Not.AllocatingGCMemory(), "unchanged value");
            Assert.That(Changed, UnityConstraints.Is.Not.AllocatingGCMemory(), "changed value");
            Assert.IsTrue(asFloat.IsDirty && asInt.IsDirty && asEnum.IsDirty, "the changed body must actually observe a change");
        }

        struct Pair { public int X, Y; }
        struct Paired : IComponent { public Pair Value; }
        sealed class PairComparer : System.Collections.Generic.IEqualityComparer<Pair>
        {
            public bool Equals(Pair a, Pair b) => a.X == b.X && a.Y == b.Y;
            public int GetHashCode(Pair p) => p.X * 31 + p.Y;
        }

        [Test]
        public void ComponentBinding_PlainStructProperty_WithTypedComparer_DoesNotAllocate()
        {
            // Codex Faz 2 review #4: a struct property without IEquatable boxes inside the
            // default comparer (pinned below); the comparer overload is the zero-GC path.
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Paired { Value = new Pair { X = 1, Y = 2 } });
            int changes = 0;
            var typed = new ComponentBinding<Paired, Pair>(em, e, c => c.Value, null, _ => changes++, new PairComparer());
            var byDefault = new ComponentBinding<Paired, Pair>(em, e, c => c.Value, _ => { });
            int n = 0;
            void Unchanged() => typed.Sync();
            void Changed() { n++; em.SetComponent(e, new Paired { Value = new Pair { X = n, Y = 2 } }); typed.Sync(); }
            void DefaultPath() => byDefault.Sync();
            BenchmarkSink.Prime(Unchanged);
            BenchmarkSink.Prime(Changed);
            BenchmarkSink.Prime(DefaultPath);

            Assert.That(Unchanged, UnityConstraints.Is.Not.AllocatingGCMemory(), "unchanged value");
            int before = changes;
            Assert.That(Changed, UnityConstraints.Is.Not.AllocatingGCMemory(), "changed value");
            Assert.AreEqual(before + 1, changes, "the change must be observed");
            Assert.That(DefaultPath, UnityConstraints.Is.AllocatingGCMemory(),
                "documented residual: the default comparer boxes a struct without IEquatable");
        }

        [Test]
        public void AutoSyncBinding_Sync_DoesNotAllocate()
        {
            // M03-11: _lastValue.Equals(current) on a struct without IEquatable is
            // ValueType.Equals(object): it boxes the argument (and reflects over the fields).
            using var em = new EntityManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Health { Current = 1, Ticks = 1 });
            var binding = new AutoSyncBinding<Health>(em, e, h => BenchmarkSink.Consume(h.Ticks));
            int n = 0;
            void Unchanged() => binding.Sync();
            void Changed() { n++; em.SetComponent(e, new Health { Current = n, Ticks = n }); binding.Sync(); }
            BenchmarkSink.Prime(Unchanged);
            BenchmarkSink.Prime(Changed);

            Assert.That(Unchanged, UnityConstraints.Is.Not.AllocatingGCMemory(), "unchanged value");
            Assert.That(Changed, UnityConstraints.Is.Not.AllocatingGCMemory(), "changed value");
            Assert.IsTrue(binding.IsDirty, "the changed body must actually observe a change");
        }

        // --- 2.2 view registry -----------------------------------------------------------

        sealed class PlainView : EntityView { protected override void OnBind() { } }

        [Test]
        public void ViewRegistry_MembershipChangeThenSync_DoesNotAllocate()
        {
            // M03-12: any Register/Unregister made the next AllViews read copy the whole set
            // into a new List — with one spawn per frame, per-frame garbage from the sync loop.
            using var em = new EntityManager();
            var registry = new ViewRegistry(em, null);
            var objects = new GameObject[8];
            try
            {
                var views = new PlainView[objects.Length];
                var entities = new Entity[objects.Length];
                for (int i = 0; i < objects.Length; i++)
                {
                    objects[i] = new GameObject("AllocView" + i);
                    views[i] = objects[i].AddComponent<PlainView>();
                    entities[i] = em.CreateEntity();
                    registry.Register(views[i], entities[i]); // binds once, here
                }
                // A bound view re-registers without binding again (Bind allocates: M03-40).
                void Body()
                {
                    registry.Unregister(views[3]);
                    registry.Register(views[3], entities[3]);
                    registry.ForceSyncAll();
                    registry.SyncAll();
                }
                BenchmarkSink.Prime(Body);

                Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
                Assert.AreEqual(objects.Length, registry.AllViews.Count);
            }
            finally
            {
                registry.Dispose();
                foreach (var go in objects) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        /// <summary>A view whose binding runs a callback on every Sync.</summary>
        sealed class HookView : EntityView
        {
            public Action OnSync;
            protected override void OnBind() => AddBinding(new Hook(this));
            sealed class Hook : IComponentBinding
            {
                readonly HookView _view;
                public Hook(HookView view) => _view = view;
                public void Sync() => _view.OnSync?.Invoke();
                public void Push() { }
                public bool IsDirty => true;
                public System.Type ComponentType => typeof(Position);
                public BindingSyncState SyncState => BindingSyncState.Synced;
                public string LastError => null;
                public void Dispose() { }
            }
        }

        [Test]
        public void ViewRegistry_MembershipChangeInsideHandler_ThenNestedSync_DoesNotAllocate()
        {
            // Codex Faz 2 review #3: a handler that changes membership and runs a nested pass
            // made each pass allocate a fresh snapshot.
            using var em = new EntityManager();
            var registry = new ViewRegistry(em, null);
            var objects = new GameObject[3];
            try
            {
                var views = new HookView[objects.Length];
                var entities = new Entity[objects.Length];
                for (int i = 0; i < objects.Length; i++)
                {
                    objects[i] = new GameObject("HookAlloc" + i);
                    views[i] = objects[i].AddComponent<HookView>();
                    entities[i] = em.CreateEntity();
                    registry.Register(views[i], entities[i]);
                }
                bool inner = false;
                int outerCalls = 0, innerCalls = 0, outerOthers = 0, innerOthers = 0;
                views[0].OnSync = () =>
                {
                    if (inner) { innerCalls++; return; }
                    outerCalls++;
                    inner = true;
                    registry.Unregister(views[2]);
                    registry.Register(views[2], entities[2]);
                    registry.SyncAll();
                    inner = false;
                };
                views[1].OnSync = () => { if (inner) innerOthers++; else outerOthers++; };
                views[2].OnSync = views[1].OnSync;
                void Body() => registry.SyncAll();
                BenchmarkSink.Prime(Body);
                int o0 = outerCalls, i0 = innerCalls, oo0 = outerOthers, io0 = innerOthers;

                Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());

                // The measured call ran one outer pass over all three views and, from inside
                // it, one complete nested pass.
                Assert.AreEqual(1, outerCalls - o0, "outer pass, view 0");
                Assert.AreEqual(1, innerCalls - i0, "nested pass, view 0");
                Assert.AreEqual(2, outerOthers - oo0, "outer pass, views 1 and 2");
                Assert.AreEqual(2, innerOthers - io0, "nested pass, views 1 and 2");
            }
            finally
            {
                registry.Dispose();
                foreach (var go in objects) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void ViewRegistry_MembershipChangeInsideHandler_ThenCopyViewsTo_DoesNotAllocate()
        {
            // Codex Faz 2 review #3, the "read" half: a handler that changes membership and
            // reads the views through the caller-owned buffer API. (AllViews itself hands out
            // a list that never changes afterwards, so reading it after a change allocates.)
            using var em = new EntityManager();
            var registry = new ViewRegistry(em, null);
            var objects = new GameObject[4];
            var buffer = new System.Collections.Generic.List<EntityView>(8);
            try
            {
                var views = new HookView[objects.Length];
                var entities = new Entity[objects.Length];
                for (int i = 0; i < objects.Length; i++)
                {
                    objects[i] = new GameObject("HookCopy" + i);
                    views[i] = objects[i].AddComponent<HookView>();
                    entities[i] = em.CreateEntity();
                    registry.Register(views[i], entities[i]);   // binds each view once, here
                }
                registry.Unregister(views[3]);
                // Each pass swaps views[2] and views[3] (both pre-bound), then copies.
                int current = 2;
                views[0].OnSync = () =>
                {
                    registry.Unregister(views[current]);
                    current = 5 - current;
                    registry.Register(views[current], entities[current]);
                    registry.CopyViewsTo(buffer);
                };
                void Body() => registry.SyncAll();
                BenchmarkSink.Prime(Body, 101);
                int before = current;

                Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());

                Assert.AreNotEqual(before, current, "the measured pass ran the handler");
                Assert.AreEqual(3, buffer.Count);
                Assert.IsTrue(buffer.Contains(views[0]) && buffer.Contains(views[1]) && buffer.Contains(views[current]),
                    "the copy holds the views registered after the measured swap");
                Assert.IsFalse(buffer.Contains(views[5 - current]), "the copy must not hold the view just removed");
            }
            finally
            {
                registry.Dispose();
                foreach (var go in objects) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        // --- 2.3 queries -----------------------------------------------------------------

        struct AddOne : IJobComponent<Position> { public void Execute(int entity, ref Position p) => p.X += 1; }

        sealed class NonCapturingSystem : SystemBase
        {
            protected override void OnUpdate(float deltaTime)
            {
                ForEach((int e, ref Position p) => p.X += 1);
                ForEach((int e, ref Position p, ref Velocity v) => p.X += v.X);
            }
        }

        static void AddAll(EntityManager em, Entity e)
        {
            em.AddComponent(e, new A1()); em.AddComponent(e, new A2()); em.AddComponent(e, new A3());
            em.AddComponent(e, new A4()); em.AddComponent(e, new A5()); em.AddComponent(e, new A6());
            em.AddComponent(e, new A7()); em.AddComponent(e, new A8()); em.AddComponent(e, new A9());
        }

        [Test]
        public void ForEach_NonCapturingDelegate_AllArities_DoNotAllocate()
        {
            // Benchmarks.md: "Query Iteration | 0 bytes". Every hand-written delegate arity
            // (1-8), the generated 9, the struct-job form and the SystemBase forwarders; the
            // components are checked afterwards so an empty iteration cannot pass.
            using var em = new EntityManager();
            const int N = 32;
            for (int i = 0; i < N; i++)
            {
                var e = em.CreateEntity();
                em.AddComponent(e, new Position { X = 0 });
                em.AddComponent(e, new Velocity { X = 1 });
                AddAll(em, e);
            }
            var system = new NonCapturingSystem();
            system.Inject(em);
            system.Initialize();
            var job = new AddOne();
            void Body()
            {
                em.ForEach((int e, ref Position p) => p.X += 1);
                em.ForEach((int e, ref Position p, ref Velocity v) => p.X += v.X);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c) => c.V += 1);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d) => d.V += 1);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f) => f.V += 1);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g) => g.V += 1);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g, ref A7 h) => h.V += 1);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g, ref A7 h, ref A8 k) => k.V += 1);
                em.ForEach((int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g, ref A7 h, ref A8 k, ref A9 m) => m.V += 1);
                em.Query().Select<Position>().ForEach(ref job);
                system.Update(0.016f);
            }
            BenchmarkSink.Prime(Body);
            long posBefore = SumX(em), aBefore = SumA(em);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());

            // One measured Body: Position +1 +1 +1 (job) +1 +1 (system) per entity, and each of
            // A3..A9 +1 per entity.
            Assert.AreEqual(posBefore + 5 * N, SumX(em), "Position");
            Assert.AreEqual(aBefore + 7 * N, SumA(em), "A3..A9");
            system.Dispose();
        }

        static long SumX(EntityManager em)
        {
            long sum = 0;
            em.ForEach(ref sum, static (ref long s, int e, ref Position p) => s += (long)p.X);
            return sum;
        }

        static long SumA(EntityManager em)
        {
            long sum = 0;
            em.ForEach(ref sum, static (ref long s, int e, ref A3 c) => s += c.V);
            em.ForEach(ref sum, static (ref long s, int e, ref A4 c) => s += c.V);
            em.ForEach(ref sum, static (ref long s, int e, ref A5 c) => s += c.V);
            em.ForEach(ref sum, static (ref long s, int e, ref A6 c) => s += c.V);
            em.ForEach(ref sum, static (ref long s, int e, ref A7 c) => s += c.V);
            em.ForEach(ref sum, static (ref long s, int e, ref A8 c) => s += c.V);
            em.ForEach(ref sum, static (ref long s, int e, ref A9 c) => s += c.V);
            return sum;
        }

        struct Step { public float Dt; public int Visited; }

        sealed class StateSystem : SystemBase
        {
            public int Visited;
            protected override void OnUpdate(float deltaTime)
            {
                // The documented system form: deltaTime in the state, the lambda static.
                var step = new Step { Dt = deltaTime };
                ForEach(ref step, static (ref Step s, int e, ref Position p) => { p.X += s.Dt; s.Visited++; });
                ForEach(ref step, static (ref Step s, int e, ref Position p, ref Velocity v) => { p.X += v.X * s.Dt; s.Visited++; });
                ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g, ref A7 h, ref A8 k) => { a.V += 1; s.Visited++; });
                Visited = step.Visited;
            }
        }

        [Test]
        public void ForEach_StateCarrying_AllArities_DoNotAllocate_AndCarryTheState()
        {
            // M02-06: the documented form captured deltaTime and allocated a closure and a
            // delegate per call. The state overloads take it by ref instead. New API, so this
            // gate cannot run on the old code; its counterpart below pins the old form red.
            using var em = new EntityManager();
            const int N = 16;
            for (int i = 0; i < N; i++)
            {
                var e = em.CreateEntity();
                em.AddComponent(e, new Position { X = i });
                em.AddComponent(e, new Velocity { X = 1 });
                AddAll(em, e);
            }
            var system = new StateSystem();
            system.Inject(em);
            system.Initialize();
            var step = new Step { Dt = 0.5f };
            void Body()
            {
                step.Visited = 0;
                em.ForEach(ref step, static (ref Step s, int e, ref Position p) => { p.X += s.Dt; s.Visited++; });
                em.ForEach(ref step, static (ref Step s, int e, ref Position p, ref Velocity v) => { p.X += v.X; s.Visited++; });
                em.ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c) => s.Visited++);
                em.ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d) => s.Visited++);
                em.ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f) => s.Visited++);
                em.ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g) => s.Visited++);
                em.ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g, ref A7 h) => s.Visited++);
                em.ForEach(ref step, static (ref Step s, int e, ref A1 a, ref A2 b, ref A3 c, ref A4 d, ref A5 f, ref A6 g, ref A7 h, ref A8 k) => s.Visited++);
                em.Query().Select<Position, Velocity>().ForEach(ref step, static (ref Step s, int e, ref Position p, ref Velocity v) => s.Visited++);
                system.Update(0.25f);
            }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.AreEqual(9 * N, step.Visited, "every overload visited every entity and its writes to the state came back");
            Assert.AreEqual(3 * N, system.Visited);
            system.Dispose();
        }

        [Test]
        public void ForEach_CapturingDelegate_Allocates_TheCostTheStateOverloadsRemove()
        {
            // Pins the reason the state-carrying overloads exist: a lambda that captures a
            // local allocates a closure and a delegate on every call (M02-06).
            using var em = new EntityManager();
            var e0 = em.CreateEntity();
            em.AddComponent(e0, new Position());
            float dt = 0.016f;
            void Body() { em.ForEach((int e, ref Position p) => p.X += dt); }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.AllocatingGCMemory());
        }

        // --- ECB, pool, timer, publish ---------------------------------------------------

        [Test]
        public void EntityCommandBuffer_RecordAndPlayback_DoesNotAllocate()
        {
            using var em = new EntityManager();
            var ecb = new EntityCommandBuffer(Allocator.Persistent);
            try
            {
                void Body()
                {
                    var e = em.CreateEntity();
                    ecb.Clear();
                    ecb.AddComponent(e, new Position { X = 1 });
                    ecb.SetComponent(e, new Position { X = 2 });
                    ecb.AddComponent(e, new Velocity { X = 3 });
                    ecb.RemoveComponent<Velocity>(e);
                    ecb.DestroyEntity(e);
                    ecb.Playback(em);
                }
                BenchmarkSink.Prime(Body, 200);

                Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            }
            finally { ecb.Dispose(); }
        }

        sealed class Pooled { public int Uses; }

        [Test]
        public void ObjectPool_SpawnDespawn_DoesNotAllocate()
        {
            using var pool = new ObjectPool<Pooled>(() => new Pooled(), p => p.Uses++, p => { }, initialSize: 8);
            var held = new Pooled[4];
            void Body()
            {
                for (int i = 0; i < held.Length; i++) held[i] = pool.Spawn();
                for (int i = 0; i < held.Length; i++) pool.Despawn(held[i]);
            }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
        }

        [Test]
        public void TimerService_UpdateWithLiveTimers_DoesNotAllocate()
        {
            using var timers = new TimerService();
            int fired = 0;
            Action tick = () => fired++;
            for (int i = 0; i < 16; i++) timers.Every(0.01f, tick);
            void Body()
            {
                timers.After(0.005f, tick);   // pooled entry, recycled index
                timers.Update(0.02f);         // every timer fires; the one-shot retires
            }
            BenchmarkSink.Prime(Body);

            int before = fired;
            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.Greater(fired, before, "the measured update must actually fire timers");
        }

        [Test]
        public void EventBus_PublishToSeveralHandlers_AndNested_DoesNotAllocate()
        {
            using var bus = new EventBus();
            long sum = 0;
            bus.Subscribe<Ping>(p => sum += p.Value);
            bus.Subscribe<Ping>(p => sum += 2 * p.Value);
            bus.Subscribe<Ping>(p => bus.Publish(new Sig { Value = p.Value }));
            bus.Subscribe<Sig>(s => sum += s.Value);
            void Body() => bus.Publish(new Ping { Value = 1 });
            BenchmarkSink.Prime(Body);
            long before = sum;

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.AreEqual(before + 4, sum, "1 + 2 from the Ping handlers, 1 from the nested Sig");
        }

        // --- 2.5 scopes ------------------------------------------------------------------

        sealed class DisposableScoped : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }

        // Distinct service types for a container that, like a real game's, holds far more
        // registrations than scoped ones.
        class M0 { } class M1 { } class M2 { } class M3 { } class M4 { } class M5 { } class M6 { } class M7 { }
        class M8 { } class M9 { } class M10 { } class M11 { } class M12 { } class M13 { } class M14 { } class M15 { }
        sealed class Pair<TA, TB> { }

        internal static ContainerBuilder WideBuilder(int singletons)
        {
            var bases = new[] { typeof(M0), typeof(M1), typeof(M2), typeof(M3), typeof(M4), typeof(M5), typeof(M6), typeof(M7),
                                typeof(M8), typeof(M9), typeof(M10), typeof(M11), typeof(M12), typeof(M13), typeof(M14), typeof(M15) };
            var builder = new ContainerBuilder();
            int n = 0;
            for (int i = 0; i < bases.Length && n < singletons; i++)
                for (int j = 0; j < bases.Length && n < singletons; j++, n++)
                {
                    var t = typeof(Pair<,>).MakeGenericType(bases[i], bases[j]);
                    builder.Register(t, t, Lifetime.Singleton);
                }
            return builder;
        }

        [Test]
        public void ContainerScope_Dispose_DoesNotAllocate()
        {
            // M01-12: Dispose allocated a List and a HashSet over the acquired instances every
            // time, for a backstop its own comment said could not fire.
            var builder = WideBuilder(200);
            builder.Register<DisposableScoped>(Lifetime.Scoped);
            builder.Register<Scoped>(Lifetime.Scoped);
            using var container = builder.Build();
            for (int i = 0; i < 50; i++)
            {
                var warm = container.CreateScope();
                warm.Resolve<DisposableScoped>();
                warm.Resolve<Scoped>();
                warm.Dispose();
            }
            var scope = container.CreateScope();
            var owned = scope.Resolve<DisposableScoped>();
            scope.Resolve<Scoped>();
            var empty = container.CreateScope();

            Assert.That(() => scope.Dispose(), UnityConstraints.Is.Not.AllocatingGCMemory(), "dispose with instances");
            Assert.That(() => empty.Dispose(), UnityConstraints.Is.Not.AllocatingGCMemory(), "dispose with nothing resolved");
            Assert.IsTrue(owned.Disposed);
        }

        [Strada.Core.DI.Attributes.TrackTransientDisposal]
        sealed class TrackedTransient : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }

        [Test]
        public void ContainerScope_Dispose_WithManyAcquisitions_DoesNotAllocate()
        {
            // Review round 2, B2: past 32 acquisitions the duplicate-ownership check switched to a
            // HashSet allocated on every Dispose. 48 distinct tracked transients, one scope.
            const int Acquired = 48;
            var builder = new ContainerBuilder();
            builder.Register<TrackedTransient>(Lifetime.Transient);
            using var container = builder.Build();
            for (int w = 0; w < 20; w++)
            {
                var warm = container.CreateScope();
                for (int i = 0; i < Acquired; i++) warm.Resolve<TrackedTransient>();
                warm.Dispose();
            }
            var scope = container.CreateScope();
            var last = default(TrackedTransient);
            for (int i = 0; i < Acquired; i++) last = scope.Resolve<TrackedTransient>();

            Assert.That(() => scope.Dispose(), UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.IsTrue(last.Disposed, "the scope owns its tracked transients");
        }

        [Test]
        public void ContainerScope_CreateAndDispose_AllocatesOnlyTheScope_WhateverTheRegistrationCount()
        {
            // M01-12: every scope allocated object[allRegistrations] plus a WeakReference. The
            // recorder counts allocations, not bytes: the scope object and its lock are the
            // two that remain; the slot array waits for the first scoped resolve.
            var builder = WideBuilder(200);
            builder.Register<Scoped>(Lifetime.Scoped);
            using var container = builder.Build();
            void Body() { container.CreateScope().Dispose(); }
            BenchmarkSink.Prime(Body);

            int count = CountGcAllocations(Body);
            Assert.LessOrEqual(count, 2, $"create + dispose of an unused scope made {count} GC allocations");
        }

        sealed class GateView : Strada.Core.Patterns.View { }

        sealed class GateMediator : EntityMediator<GateView>
        {
            public int Updates;
            protected override void OnBind() => AutoSync<Position>(_ => { });
            protected override void OnUnbind() { }
            protected override void OnUpdate(float deltaTime) => Updates++;
        }

        [Test]
        public void MediatorRegistry_UpdateAll_DoesNotAllocate()
        {
            // M03-04: the per-frame mediator driver.
            using var em = new EntityManager();
            var builder = new ContainerBuilder();
            builder.RegisterInstance(em);
            using var container = builder.Build();
            var go = new GameObject("gate view");
            try
            {
                var registry = new MediatorRegistry(container);
                var view = go.AddComponent<GateView>();
                GateMediator last = null;
                for (int i = 0; i < 8; i++)
                {
                    var e = em.CreateEntity();
                    em.AddComponent(e, new Position { X = i });
                    last = registry.Create<GateMediator, GateView>(e, view);
                }
                void Body() => registry.UpdateAll(0.016f);
                BenchmarkSink.Prime(Body);
                int before = last.Updates;

                Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
                Assert.That(last.Updates, NUnit.Framework.Is.GreaterThan(before), "UpdateAll did not reach the mediators");
                registry.Dispose();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(go);
            }
        }

        sealed class GateDescriptor : Strada.Core.ECS.Archetypes.EntityDescriptor
        {
            protected override void Define() => Add<Position>();
        }

        [Test]
        public void ArchetypeManager_GetEntitiesIntoList_DoesNotAllocate()
        {
            // M02-02: the caller-buffer form of the snapshot, for per-frame reads.
            using var em = new EntityManager();
            using var archetypes = new Strada.Core.ECS.Archetypes.ArchetypeManager(em);
            archetypes.CreateEntities<GateDescriptor>(32);
            var buffer = new System.Collections.Generic.List<Entity>(64);
            void Body() => archetypes.GetEntities<GateDescriptor>(buffer);
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.That(buffer.Count, NUnit.Framework.Is.EqualTo(32));
        }

        [Test]
        public void ECSAdapter_SetComponent_WithPublishSyncEvents_DoesNotAllocate()
        {
            // M10-13: the opt-in publisher reads the old value and publishes a struct event.
            using var adapter = new ECSAdapter(new Strada.Core.ECS.World.ECSBuilder().Build()) { PublishSyncEvents = true };
            var e = adapter.CreateEntity();
            adapter.AddComponent(e, new Position { X = 0 });
            int seen = 0;
            using var token = adapter.EventBus.Subscribe<ComponentChanged<Position>>(_ => seen++);
            float x = 0;
            void Body() => adapter.SetComponent(e, new Position { X = ++x });
            BenchmarkSink.Prime(Body);
            int before = seen;

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.That(seen, NUnit.Framework.Is.GreaterThan(before), "no ComponentChanged was published");
        }

        // --- Faz 3: batch structural changes and scope registrations ----------------------

        struct BatchPos : IComponent { public int X; }
        struct BatchTag : IComponent { }

        [Test]
        public void EntityManager_BatchAddRemoveDestroy_DoNotAllocateInSteadyState()
        {
            using var em = new EntityManager();
            var entities = new NativeArray<Entity>(256, Allocator.Persistent);
            var values = new NativeArray<BatchPos>(256, Allocator.Persistent);
            try
            {
                em.CreateEntities(entities);
                int tagged = 0, alive = 0;
                void Body()
                {
                    em.AddComponents(entities, values);
                    em.AddComponents<BatchTag>(entities);
                    em.RemoveComponents<BatchTag>(entities);
                    em.AddComponentToAllWith<BatchPos, BatchTag>();
                    tagged = em.Store.TryGetStorage<BatchTag>().Count;
                    em.RemoveComponentFromAll<BatchTag>();
                    em.DestroyEntities(entities);
                    em.CreateEntities(entities);
                    em.AddComponents<BatchTag>(entities);
                    em.DestroyAllWith<BatchTag>();
                    em.CreateEntities(entities);
                    em.DestroyEntities(entities);
                    em.CreateEntities(entities, values);   // create with a value array
                    alive = em.EntityCount;
                }
                BenchmarkSink.Prime(Body);

                Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
                Assert.That(tagged, NUnit.Framework.Is.EqualTo(256), "the batch add by component reached every entity");
                Assert.That(alive, NUnit.Framework.Is.EqualTo(256), "destroyed and recreated");
            }
            finally
            {
                entities.Dispose();
                values.Dispose();
            }
        }

        [Test]
        public void ContainerScope_ScopeRegistration_ResolveAfterTheFirst_DoesNotAllocate()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>(Lifetime.Scoped);
            using var container = builder.Build();
            using var scope = container.CreateScope(s => s.Register<Consumer>().Register<Scoped>());
            var consumer = scope.Resolve<Consumer>();
            scope.Resolve<Scoped>();
            void Body() { BenchmarkSink.Consume(scope.Resolve<Consumer>()); BenchmarkSink.Consume(scope.Resolve<Scoped>()); }
            BenchmarkSink.Prime(Body);

            Assert.That(Body, UnityConstraints.Is.Not.AllocatingGCMemory());
            Assert.AreSame(consumer, scope.Resolve<Consumer>());
        }

        [Test]
        public void ContainerScope_WithARegistration_CreateResolveDispose_AllocatesABoundedSet()
        {
            // The builder, its entry array, the scope and its lock, the slot array and the
            // instance itself: six. A per-registration or per-resolve allocation beyond these
            // (a wrapper delegate, a boxed entry, a list) fails here.
            using var container = new ContainerBuilder().Build();
            void Body() { using var scope = container.CreateScope(s => s.Register<Scoped>()); BenchmarkSink.Consume(scope.Resolve<Scoped>()); }
            BenchmarkSink.Prime(Body);

            int count = CountGcAllocations(Body);
            Assert.LessOrEqual(count, 6, $"create + register + resolve + dispose made {count} GC allocations");
        }
    }
}
