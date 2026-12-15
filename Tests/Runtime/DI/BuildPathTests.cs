using System;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// The build path that indexes registrations by type id. The builder keeps its registrations
    /// in a list and the container's id table makes the last one of a key win; a type's compiled
    /// constructor call is made once per process and shared by every container, each of which
    /// hands it its own dependency layout; and each container still guards the first
    /// construction of every registration against a constructor cycle.
    /// </summary>
    [TestFixture]
    public sealed class BuildPathTests
    {
        // Constructed often enough here (more than the compile threshold of four) that its
        // compiled constructor call exists before the later containers build it.
        private const int Warm = 8;

        // The per-type constructor plan is internal (no InternalsVisibleTo for tests): read it
        // and its test hooks by reflection.
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static readonly Type PlanType = typeof(Container).GetNestedType("ConstructorPlan", BindingFlags.NonPublic);
        private static object PlanOf(Type type) => PlanType.GetMethod("For", Any).Invoke(null, new object[] { type });
        private static Delegate ActivatorOf(Type type) => (Delegate)PlanType.GetProperty("Activator", Any).GetValue(PlanOf(type));
        private static int CompilationsOf(Type type) => (int)PlanType.GetProperty("Compilations", Any).GetValue(PlanOf(type));
        private static int ConstructionsOf(Type type) => (int)PlanType.GetProperty("Constructions", Any).GetValue(PlanOf(type));
        private static void ForceExpressionActivator(bool on) => PlanType.GetField("ForceExpressionActivatorForTests", Any).SetValue(null, on);
        private static void SetCompilingHook(Action hook) => PlanType.GetField("CompilingForTests", Any).SetValue(null, hook);
        private static void SimulateNoDynamicCode(bool on) => PlanType.GetField("SimulateNoDynamicCodeForTests", Any).SetValue(null, on);

        /// <summary>
        /// Whether this runtime compiles a type's constructor call at all. IL2CPP does not: there
        /// an expression is interpreted, slower than the reflection it would replace, so every
        /// type stays on reflection and the tests below expect no compiled call instead.
        /// </summary>
        private static bool RuntimeCompiles => (bool)PlanType.GetProperty("CompilesCalls", Any).GetValue(null);

        private static void AssertCompiledWhereTheRuntimeCompiles(Type type, string because)
        {
            if (RuntimeCompiles) Assert.That(ActivatorOf(type), Is.Not.Null, because);
            else Assert.That(ActivatorOf(type), Is.Null, "a runtime without compiled dynamic code keeps reflection: " + because);
        }

        public sealed class Dep { }
        public sealed class OtherDep { }
        public sealed class Consumer
        {
            public readonly Dep Dep;
            public readonly OtherDep Other;
            public Consumer(OtherDep other, Dep dep) { Other = other; Dep = dep; }
        }
        // Registered ahead of Consumer in some containers, so that Consumer's dependency
        // indices start somewhere other than the start of the container's index array.
        public sealed class Padding1 { public Padding1(Dep dep) { } }
        public sealed class Padding2 { public Padding2(OtherDep dep, Dep dep2) { } }

        [Test]
        public void ACompiledConstructorCall_ServesEveryContainer_WithThatContainersOwnDependencies()
        {
            // A: Dep and OtherDep as singletons, Consumer first.
            var a = new ContainerBuilder();
            a.Register<Consumer>(Lifetime.Transient);
            a.Register<OtherDep>();
            a.Register<Dep>();
            using var containerA = a.Build();
            for (int i = 0; i < Warm; i++)
            {
                var c = containerA.Resolve<Consumer>();
                Assert.That(c.Dep, Is.SameAs(containerA.Resolve<Dep>()));
                Assert.That(c.Other, Is.SameAs(containerA.Resolve<OtherDep>()));
            }

            // The call is compiled now. Every later construction below goes through this one
            // delegate: none of them is counted as a reflection construction again.
            var activator = ActivatorOf(typeof(Consumer));
            AssertCompiledWhereTheRuntimeCompiles(typeof(Consumer), "Consumer's call is compiled after Warm constructions");
            int reflected = ConstructionsOf(typeof(Consumer));

            // B: other registrations first, so Consumer's run of dependency indices sits at a
            // non-zero offset, and its dependencies at other indices than in A.
            var b = new ContainerBuilder();
            b.Register<Dep>();
            b.Register<Padding2>(Lifetime.Transient);
            b.Register<Padding1>(Lifetime.Transient);
            b.Register<OtherDep>();
            b.Register<Consumer>(Lifetime.Transient);
            using var containerB = b.Build();
            for (int i = 0; i < 3; i++)
            {
                var c = containerB.Resolve<Consumer>();
                Assert.That(c.Dep, Is.SameAs(containerB.Resolve<Dep>()), "B's own Dep");
                Assert.That(c.Other, Is.SameAs(containerB.Resolve<OtherDep>()), "B's own OtherDep");
                Assert.That(c.Dep, Is.Not.SameAs(containerA.Resolve<Dep>()));
            }

            // C: Dep is a registered instance (handed to the call as a constant), OtherDep a
            // transient type registration.
            var dep = new Dep();
            var cb = new ContainerBuilder();
            cb.Register<Padding1>(Lifetime.Transient);
            cb.Register<OtherDep>(Lifetime.Transient);
            cb.RegisterInstance(dep);
            cb.Register<Consumer>(Lifetime.Transient);
            using var containerC = cb.Build();
            for (int i = 0; i < 3; i++)
            {
                var c = containerC.Resolve<Consumer>();
                Assert.That(c.Dep, Is.SameAs(dep), "C's registered instance");
                Assert.That(c.Other, Is.Not.Null);
            }

            // And from a scope of C: the scope is the resolver the call is handed.
            using var scope = containerC.CreateScope();
            Assert.That(scope.Resolve<Consumer>().Dep, Is.SameAs(dep));

            // D: Dep is scoped, so only a scope can build it, and each scope its own. A call
            // handed the root container instead of the scope fails; one handed the wrong
            // scope returns the other scope's Dep.
            var d = new ContainerBuilder();
            d.Register<OtherDep>();
            d.Register<Dep>(Lifetime.Scoped);
            d.Register<Consumer>(Lifetime.Transient);
            using var containerD = d.Build();
            using var scope1 = containerD.CreateScope();
            using var scope2 = containerD.CreateScope();
            var fromScope1 = scope1.Resolve<Consumer>();
            var fromScope2 = scope2.Resolve<Consumer>();
            Assert.That(fromScope1.Dep, Is.SameAs(scope1.Resolve<Dep>()), "scope 1's own Dep");
            Assert.That(fromScope2.Dep, Is.SameAs(scope2.Resolve<Dep>()), "scope 2's own Dep");
            Assert.That(fromScope1.Dep, Is.Not.SameAs(fromScope2.Dep));

            Assert.That(ActivatorOf(typeof(Consumer)), Is.SameAs(activator), "one compiled call, reused");
            Assert.That(CompilationsOf(typeof(Consumer)), Is.EqualTo(RuntimeCompiles ? 1 : 0));
            Assert.That(ConstructionsOf(typeof(Consumer)), Is.EqualTo(reflected),
                "no construction after the compile went through reflection");
        }

        public interface IPart { }
        public sealed class LeafPart : IPart { }
        public sealed class Machine { public Machine(IPart part) { } }
        public sealed class PartNeedingMachine : IPart { public PartNeedingMachine(Machine machine) { } }

        [TestCase(Lifetime.Transient)]
        [TestCase(Lifetime.Singleton)]
        public void AConstructorCycle_IsCaughtInEachContainer_EvenOnceTheTypesCallIsCompiled(Lifetime lifetime)
        {
            // Machine completes (and gets its compiled call) where IPart is a leaf...
            var clean = new ContainerBuilder { ValidateOnBuild = false };
            clean.Register<IPart, LeafPart>(Lifetime.Transient);
            clean.Register<Machine>(Lifetime.Transient);
            using (var container = clean.Build())
                for (int i = 0; i < Warm; i++) Assert.That(container.Resolve<Machine>(), Is.Not.Null);

            // ...and is part of a cycle where IPart needs a Machine. Without validation only the
            // first-construction guard stands between this resolve and a stack overflow, which
            // nothing can catch; a completed construction elsewhere proves nothing here.
            var cyclic = new ContainerBuilder { ValidateOnBuild = false };
            cyclic.Register<IPart, PartNeedingMachine>(lifetime);
            cyclic.Register<Machine>(lifetime);
            using var cyclicContainer = cyclic.Build();
            AssertCompiledWhereTheRuntimeCompiles(typeof(Machine), "Machine's call is compiled");
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var ex = Assert.Throws<InvalidOperationException>(() => cyclicContainer.Resolve<Machine>());
                // Machine is the type entered twice. A guard that let an already-compiled
                // Machine through unchecked would be caught one step later, on
                // PartNeedingMachine, and name that type instead.
                Assert.That(ex.Message, Does.Contain("Circular dependency"));
                Assert.That(ex.Message, Does.Contain("'Machine'"));
            }
        }

        // A constructor that keeps failing is never compiled: only a construction that
        // completed counts toward the compile. Otherwise a cyclic type would earn a compiled
        // call from its failed attempts alone.
        [Test]
        public void FailedConstructions_DoNotCountTowardTheCompile()
        {
            var cyclic = new ContainerBuilder { ValidateOnBuild = false };
            cyclic.Register<IPart, CyclicPart>(Lifetime.Transient);
            cyclic.Register<CyclicMachine>(Lifetime.Transient);
            using var container = cyclic.Build();
            for (int attempt = 0; attempt < Warm; attempt++)
                Assert.Throws<InvalidOperationException>(() => container.Resolve<CyclicMachine>());
            Assert.That(ActivatorOf(typeof(CyclicMachine)), Is.Null);
            Assert.That(ActivatorOf(typeof(CyclicPart)), Is.Null);
        }

        // The same for a constructor whose own body throws, after its arguments resolved: it
        // never completes, so it is never counted and never compiled.
        public sealed class AlwaysThrows { public AlwaysThrows(Dep dep) { throw new ArgumentException("always"); } }

        [Test]
        public void AConstructorThatAlwaysThrows_IsNeverCounted_NorCompiled()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dep>();
            builder.Register<AlwaysThrows>(Lifetime.Transient);
            using var container = builder.Build();
            for (int attempt = 0; attempt < Warm; attempt++)
                Assert.Throws<TargetInvocationException>(() => container.Resolve<AlwaysThrows>());
            Assert.That(ConstructionsOf(typeof(AlwaysThrows)), Is.EqualTo(0), "completed constructions");
            Assert.That(ActivatorOf(typeof(AlwaysThrows)), Is.Null);
        }

        public sealed class CyclicMachine { public CyclicMachine(IPart part) { } }
        public sealed class CyclicPart : IPart { public CyclicPart(CyclicMachine machine) { } }

        // Concurrent first compilations of one type, each in its own container: the compile
        // runs once and every caller gets the one delegate.
        public sealed class Raced { public Raced(Dep dep) { } }

        [Test]
        public void ConcurrentResolves_CompileAType_Once()
        {
            const int threads = 8;
            // Three constructions: the next one to complete reaches the compile threshold.
            for (int i = 0; i < 3; i++)
            {
                var warm = new ContainerBuilder();
                warm.Register<Dep>();
                warm.Register<Raced>(Lifetime.Transient);
                using var container = warm.Build();
                container.Resolve<Raced>();
            }
            Assert.That(ActivatorOf(typeof(Raced)), Is.Null, "not compiled yet");

            var containers = new IContainer[threads];
            for (int i = 0; i < threads; i++)
            {
                var builder = new ContainerBuilder();
                builder.Register<Dep>();
                builder.Register<Raced>(Lifetime.Transient);
                containers[i] = builder.Build();
            }

            // A slow compile, so that every thread reaches it while the first is still at it.
            SetCompilingHook(() => Thread.Sleep(50));
            var errors = new Exception[threads];
            try
            {
                var barrier = new Barrier(threads);
                var workers = new Thread[threads];
                for (int i = 0; i < threads; i++)
                {
                    int t = i;
                    workers[t] = new Thread(() =>
                    {
                        try
                        {
                            barrier.SignalAndWait();
                            containers[t].Resolve<Raced>();
                        }
                        catch (Exception e) { errors[t] = e; }
                    });
                    workers[t].Start();
                }
                foreach (var worker in workers) worker.Join();
            }
            finally
            {
                SetCompilingHook(null);
                foreach (var container in containers) container.Dispose();
            }

            foreach (var error in errors) Assert.That(error, Is.Null);
            AssertCompiledWhereTheRuntimeCompiles(typeof(Raced), "compiled by the racing resolves");
            Assert.That(CompilationsOf(typeof(Raced)), Is.EqualTo(RuntimeCompiles ? 1 : 0));
        }

        // A struct implementation behind an interface: the compiled call returns it boxed,
        // on the emitted path and on the expression path (the one IL2CPP uses).
        public interface IValueService { IContainer Owner { get; } }
        public struct EmittedValueService : IValueService
        {
            public EmittedValueService(IContainer owner) { Owner = owner; }
            public IContainer Owner { get; }
        }
        public struct ExpressionValueService : IValueService
        {
            public ExpressionValueService(IContainer owner) { Owner = owner; }
            public IContainer Owner { get; }
        }

        [TestCase(typeof(EmittedValueService), false)]
        [TestCase(typeof(ExpressionValueService), true)]
        public void AStructImplementation_IsReturnedBoxed_ByTheCompiledCall(Type implementation, bool expression)
        {
            ForceExpressionActivator(expression);
            try
            {
                for (int i = 0; i < Warm; i++)
                {
                    var builder = new ContainerBuilder();
                    builder.Register(typeof(IValueService), implementation, Lifetime.Singleton);
                    using var container = builder.Build();
                    var service = container.Resolve<IValueService>();
                    Assert.That(service, Is.TypeOf(implementation));
                    Assert.That(service.Owner, Is.SameAs(container));
                }
            }
            finally { ForceExpressionActivator(false); }
            AssertCompiledWhereTheRuntimeCompiles(implementation, "built through the compiled call");
        }

        // A constructor that throws surfaces as it did before compiled calls were shared: as
        // the TargetInvocationException a reflection call raises, with the constructor's own
        // exception inside, whether or not the type's call is compiled yet.
        private static bool s_fail;
        // The exception the last failing constructor threw: the one that must come out inside
        // the TargetInvocationException, itself and not merely one of its type.
        private static Exception s_thrown;
        public sealed class FragileCold { public FragileCold(Dep dep) { if (s_fail) throw s_thrown = new ArgumentException("cold"); } }
        public sealed class FragileEmitted { public FragileEmitted(Dep dep) { if (s_fail) throw s_thrown = new ArgumentException("emitted"); } }
        public sealed class FragileExpression { public FragileExpression(Dep dep) { if (s_fail) throw s_thrown = new ArgumentException("expression"); } }

        private static IContainer FragileContainer<T>(Lifetime lifetime) where T : class
        {
            var builder = new ContainerBuilder();
            builder.Register<Dep>();
            builder.Register<T>(lifetime);
            return builder.Build();
        }

        private static void AssertWrapped<T>(IContainer container) where T : class
        {
            s_thrown = null;
            var ex = Assert.Throws<TargetInvocationException>(() => container.Resolve<T>());
            Assert.That(s_thrown, Is.Not.Null, "the constructor ran and threw");
            Assert.That(ex.InnerException, Is.SameAs(s_thrown), "the constructor's own exception, inside");
        }

        [Test]
        public void AThrowingConstructor_BeforeItsCallIsCompiled_SurfacesAsTargetInvocationException()
        {
            s_fail = true;
            try
            {
                using var container = FragileContainer<FragileCold>(Lifetime.Singleton);
                AssertWrapped<FragileCold>(container);
                Assert.That(ActivatorOf(typeof(FragileCold)), Is.Null);
            }
            finally { s_fail = false; }
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AThrowingConstructor_OnceItsCallIsCompiled_StillSurfacesAsTargetInvocationException(bool expression)
        {
            ForceExpressionActivator(expression);
            try
            {
                if (expression) Check<FragileExpression>();
                else Check<FragileEmitted>();
            }
            finally
            {
                ForceExpressionActivator(false);
                s_fail = false;
            }

            void Check<T>() where T : class
            {
                // Singletons in separate containers: the call is compiled by the constructions
                // of other containers, and the next container's first construction uses it.
                for (int i = 0; i < Warm; i++)
                    using (var warm = FragileContainer<T>(Lifetime.Singleton)) warm.Resolve<T>();
                AssertCompiledWhereTheRuntimeCompiles(typeof(T), "compiled by the warm containers");

                // A transient resolved on its compiled call already (the steady-state path).
                using var transient = FragileContainer<T>(Lifetime.Transient);
                for (int i = 0; i < Warm; i++) transient.Resolve<T>();

                s_fail = true;
                using (var next = FragileContainer<T>(Lifetime.Singleton)) AssertWrapped<T>(next);
                AssertWrapped<T>(transient);
            }
        }

        // The same contract for a scope's own registrations (ScopeTypeFactory), which build
        // through reflection for the first constructions of a type and then, where the
        // runtime compiles, through a compiled expression of their own.
        public sealed class ScopeFragileCompiled { public ScopeFragileCompiled(Dep dep) { if (s_fail) throw s_thrown = new ArgumentException("scope compiled"); } }
        public sealed class ScopeFragileReflected { public ScopeFragileReflected(Dep dep) { if (s_fail) throw s_thrown = new ArgumentException("scope reflected"); } }

        private static void AssertScopeWrapped<T>(IContainer root) where T : class
        {
            // Warmed past the scope factory's compile threshold, in scopes of their own.
            for (int i = 0; i < Warm; i++)
                using (var warm = root.CreateScope(s => s.Register<T>(Lifetime.Transient))) Assert.That(warm.Resolve<T>(), Is.Not.Null);
            if (RuntimeCompiles) Assert.That(ScopeFactoryCompiledCallOf(typeof(T)), Is.Not.Null, "warmed onto the compiled call");
            else Assert.That(ScopeFactoryCompiledCallOf(typeof(T)), Is.Null, "a runtime without compiled dynamic code keeps reflection");

            using var scope = root.CreateScope(s => s.Register<T>(Lifetime.Transient));
            s_fail = true;
            s_thrown = null;
            var ex = Assert.Throws<TargetInvocationException>(() => scope.Resolve<T>());
            Assert.That(s_thrown, Is.Not.Null, "the constructor ran and threw");
            Assert.That(ex.InnerException, Is.SameAs(s_thrown), "the constructor's own exception, inside");
            s_fail = false;
            Assert.That(scope.Resolve<T>(), Is.Not.Null, "a construction after the failure");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void AThrowingConstructor_InAScopeRegistration_SurfacesAsTargetInvocationException_CompiledOrNot(bool reflectionOnly)
        {
            SimulateNoDynamicCode(reflectionOnly);
            try
            {
                var builder = new ContainerBuilder();
                builder.Register<Dep>();
                using var root = builder.Build();
                if (reflectionOnly) AssertScopeWrapped<ScopeFragileReflected>(root);
                else AssertScopeWrapped<ScopeFragileCompiled>(root);
            }
            finally
            {
                s_fail = false;
                SimulateNoDynamicCode(false);
            }
        }

        // ---------------------------------------------------------------------------------
        // A runtime without compiled dynamic code (IL2CPP). There Expression.Compile returns
        // an interpreted lambda, measured at about five times ConstructorInfo.Invoke per
        // object, so a type must never move off reflection. The switch below makes this
        // runtime behave as such a one; each test uses its own types, because a type's
        // compiled call, once made, is kept for the process.
        // ---------------------------------------------------------------------------------

        public sealed class AotDep { }
        public sealed class AotOtherDep { }
        public sealed class AotConsumer
        {
            public readonly AotDep Dep;
            public readonly AotOtherDep Other;
            public AotConsumer(AotOtherDep other, AotDep dep) { Other = other; Dep = dep; }
        }
        public sealed class AotLeaf { }
        public sealed class AotScopedConsumer
        {
            public readonly AotDep Dep;
            public AotScopedConsumer(AotDep dep) { Dep = dep; }
        }

        private static object ScopeFactoryCompiledCallOf(Type type)
        {
            var factory = typeof(Container).Assembly.GetType("Strada.Core.DI.ScopeTypeFactory`1").MakeGenericType(type);
            var instance = factory.GetField("Instance", Any).GetValue(null);
            return factory.GetField("_compiled", Any).GetValue(instance);
        }

        [Test]
        public void WithoutCompiledDynamicCode_NoTypeIsEverCompiled_AndEachContainerStillGetsItsOwnDependencies()
        {
            SimulateNoDynamicCode(true);
            try
            {
                Assert.That(RuntimeCompiles, Is.False, "the switch stands for a runtime that cannot compile");

                // Far past the compile threshold, in one container and across many.
                var a = new ContainerBuilder();
                a.Register<AotConsumer>(Lifetime.Transient);
                a.Register<AotOtherDep>();
                a.Register<AotDep>();
                a.Register<AotLeaf>(Lifetime.Transient);
                using var containerA = a.Build();
                for (int i = 0; i < Warm * 4; i++)
                {
                    var c = containerA.Resolve<AotConsumer>();
                    Assert.That(c.Dep, Is.SameAs(containerA.Resolve<AotDep>()));
                    Assert.That(c.Other, Is.SameAs(containerA.Resolve<AotOtherDep>()));
                    Assert.That(containerA.Resolve<AotLeaf>(), Is.Not.Null);
                }
                for (int i = 0; i < Warm; i++)
                {
                    var b = new ContainerBuilder();
                    b.Register<AotDep>();
                    b.Register<AotOtherDep>(Lifetime.Transient);
                    b.Register<AotConsumer>(Lifetime.Singleton);
                    using var containerB = b.Build();
                    var c = containerB.Resolve<AotConsumer>();
                    Assert.That(c.Dep, Is.SameAs(containerB.Resolve<AotDep>()), "B's own Dep");
                    Assert.That(c.Dep, Is.Not.SameAs(containerA.Resolve<AotDep>()));
                }

                // A registered instance (a constant argument) and a scoped dependency.
                var dep = new AotDep();
                var cb = new ContainerBuilder();
                cb.RegisterInstance(dep);
                cb.Register<AotOtherDep>(Lifetime.Scoped);
                cb.Register<AotConsumer>(Lifetime.Transient);
                using var containerC = cb.Build();
                using var scope1 = containerC.CreateScope();
                using var scope2 = containerC.CreateScope();
                for (int i = 0; i < Warm; i++)
                {
                    Assert.That(scope1.Resolve<AotConsumer>().Dep, Is.SameAs(dep));
                    Assert.That(scope1.Resolve<AotConsumer>().Other, Is.SameAs(scope1.Resolve<AotOtherDep>()), "scope 1's own");
                    Assert.That(scope2.Resolve<AotConsumer>().Other, Is.SameAs(scope2.Resolve<AotOtherDep>()), "scope 2's own");
                }

                // A scope's own registrations (ScopeTypeFactory) stay on reflection too.
                for (int i = 0; i < Warm; i++)
                {
                    using var local = containerC.CreateScope(s => s.Register<AotScopedConsumer>(Lifetime.Transient));
                    Assert.That(local.Resolve<AotScopedConsumer>().Dep, Is.SameAs(dep));
                }

                foreach (var type in new[] { typeof(AotConsumer), typeof(AotDep), typeof(AotOtherDep), typeof(AotLeaf) })
                {
                    Assert.That(ActivatorOf(type), Is.Null, type.Name + ": no compiled call");
                    Assert.That(CompilationsOf(type), Is.EqualTo(0), type.Name + ": never compiled");
                }
                Assert.That(ScopeFactoryCompiledCallOf(typeof(AotScopedConsumer)), Is.Null, "the scope factory never compiles");
            }
            finally { SimulateNoDynamicCode(false); }
        }

        // The detection itself, judged by the build's backend rather than by the switch the
        // other tests follow: where code can be emitted (the Editor, a Mono player) a type
        // that is built often enough still gets its emitted call; under IL2CPP none ever does.
        public sealed class DetectedDep { }
        public sealed class Detected { public Detected(DetectedDep dep) { } }

        [Test]
        public void TheRuntimeDetection_CompilesOnMono_AndNeverOnIL2CPP()
        {
            var builder = new ContainerBuilder();
            builder.Register<DetectedDep>(Lifetime.Transient);
            builder.Register<Detected>(Lifetime.Transient);
            using var container = builder.Build();
            for (int i = 0; i < Warm; i++) Assert.That(container.Resolve<Detected>(), Is.Not.Null);
#if ENABLE_IL2CPP
            Assert.That(RuntimeCompiles, Is.False, "IL2CPP only interprets expressions");
            Assert.That(ActivatorOf(typeof(Detected)), Is.Null);
#else
            Assert.That(RuntimeCompiles, Is.True, "Mono compiles emitted IL");
            var activator = ActivatorOf(typeof(Detected));
            Assert.That(activator, Is.Not.Null, "the call is compiled after Warm constructions");
            Assert.That(activator.Method.Name, Does.StartWith("StradaActivator_"), "through the IL emitter, not an expression");
#endif
        }

        // The reflection call reuses one argument array per registration. A constructor that
        // resolves its own type again (a service locator inside a constructor) re-enters the
        // registration while the outer call's arguments are still being gathered: the inner
        // call must not take, fill or clear the outer call's array.
        public sealed class AotReentrant
        {
            public static bool ResolveAnotherInside;
            public readonly IContainer Container;
            public readonly AotReentrantPart Part;
            public AotReentrant(IContainer container, AotReentrantPart part) { Container = container; Part = part; }
        }
        public sealed class AotReentrantPart
        {
            public readonly AotReentrant Inner;
            public AotReentrantPart(IContainer container)
            {
                if (!AotReentrant.ResolveAnotherInside) return;
                AotReentrant.ResolveAnotherInside = false;
                Inner = container.Resolve<AotReentrant>();
            }
        }
        public sealed class AotScopeReentrant
        {
            public static bool ResolveAnotherInside;
            public readonly AotDep Dep;
            public readonly AotScopeReentrantPart Part;
            public AotScopeReentrant(AotDep dep, AotScopeReentrantPart part) { Dep = dep; Part = part; }
        }
        public sealed class AotScopeReentrantPart
        {
            public static IContainer Root;
            public readonly AotScopeReentrant Inner;
            public AotScopeReentrantPart()
            {
                if (!AotScopeReentrant.ResolveAnotherInside) return;
                AotScopeReentrant.ResolveAnotherInside = false;
                // Another scope registering the same type: the same per-type scope factory,
                // and not a cycle (the scope's guard is per scope and registration).
                using var other = Root.CreateScope(RegisterScopeReentrant);
                Inner = other.Resolve<AotScopeReentrant>();
            }
        }

        private static void RegisterScopeReentrant(IScopeBuilder s)
        {
            s.Register<AotScopeReentrantPart>(Lifetime.Transient);
            s.Register<AotScopeReentrant>(Lifetime.Transient);
        }

        [Test]
        public void WithoutCompiledDynamicCode_AConstructionReenteredFromInsideItself_KeepsItsOwnArguments()
        {
            SimulateNoDynamicCode(true);
            try
            {
                var builder = new ContainerBuilder();
                builder.Register<AotReentrantPart>(Lifetime.Transient);
                builder.Register<AotReentrant>(Lifetime.Transient);
                using var container = builder.Build();
                // Past the first construction, whose cycle guard would reject the re-entry.
                for (int i = 0; i < Warm; i++) Assert.That(container.Resolve<AotReentrant>().Container, Is.SameAs(container));

                AotReentrant.ResolveAnotherInside = true;
                var outer = container.Resolve<AotReentrant>();
                Assert.That(outer.Part.Inner, Is.Not.Null, "the inner construction ran");
                Assert.That(outer.Part.Inner.Container, Is.SameAs(container));
                Assert.That(outer.Container, Is.SameAs(container), "the outer call's first argument survived the inner call");
                Assert.That(container.Resolve<AotReentrant>().Container, Is.SameAs(container), "and the next call's");

                // The same through a scope's own registration.
                var dep = new AotDep();
                var sb = new ContainerBuilder();
                sb.RegisterInstance(dep);
                using var root = sb.Build();
                AotScopeReentrantPart.Root = root;
                for (int i = 0; i < Warm; i++)
                {
                    using var scope = root.CreateScope(RegisterScopeReentrant);
                    AotScopeReentrant.ResolveAnotherInside = i == Warm - 1;
                    var top = scope.Resolve<AotScopeReentrant>();
                    Assert.That(top.Dep, Is.SameAs(dep), "the outer call's first argument survived the inner call");
                    if (i == Warm - 1) Assert.That(top.Part.Inner?.Dep, Is.SameAs(dep), "the inner construction ran");
                }
            }
            finally
            {
                AotReentrant.ResolveAnotherInside = false;
                AotScopeReentrant.ResolveAnotherInside = false;
                AotScopeReentrantPart.Root = null;
                SimulateNoDynamicCode(false);
            }
        }

        // The exception contract holds on reflection for good: a constructor that throws after
        // many completed constructions surfaces as the TargetInvocationException reflection
        // raises, with its own exception inside, and the next construction works.
        public sealed class AotFragile { public AotFragile(AotDep dep) { if (s_fail) throw s_thrown = new ArgumentException("aot"); } }

        [Test]
        public void WithoutCompiledDynamicCode_AThrowingConstructor_SurfacesAsTargetInvocationException_AfterAnyNumberOfConstructions()
        {
            SimulateNoDynamicCode(true);
            try
            {
                var builder = new ContainerBuilder();
                builder.Register<AotDep>();
                builder.Register<AotFragile>(Lifetime.Transient);
                using var container = builder.Build();
                for (int i = 0; i < Warm * 2; i++) container.Resolve<AotFragile>();
                Assert.That(ActivatorOf(typeof(AotFragile)), Is.Null);

                s_fail = true;
                s_thrown = null;
                var ex = Assert.Throws<TargetInvocationException>(() => container.Resolve<AotFragile>());
                Assert.That(s_thrown, Is.Not.Null, "the constructor ran and threw");
                Assert.That(ex.InnerException, Is.SameAs(s_thrown), "the constructor's own exception, inside");
                s_fail = false;
                Assert.That(container.Resolve<AotFragile>(), Is.Not.Null, "a construction after the failure");
            }
            finally
            {
                s_fail = false;
                SimulateNoDynamicCode(false);
            }
        }

        // RegisterAlias towards IContainer: the container's own registration is not one the
        // caller made, so validation reports the alias as pointing at nothing, as it did when
        // the builder validated its own registrations. A constructor parameter of IContainer
        // itself is still satisfied.
        public sealed class NeedsDisposable { public NeedsDisposable(IDisposable disposable) { } }

        [Test]
        public void AnAliasToIContainer_FailsValidation_TheSelfRegistrationIsNotTheCallers()
        {
            var builder = new ContainerBuilder { ValidateOnBuild = true };
            builder.RegisterAlias<IDisposable, IContainer>();
            builder.Register<NeedsDisposable>();
            var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(ex.Message, Is.EqualTo("'IDisposable' is registered as another name for 'IContainer', which is not registered"));
        }

        public interface IGreeter { }
        public sealed class EnglishGreeter : IGreeter { }
        public sealed class FrenchGreeter : IGreeter { }

        [Test]
        public void TheLastRegistrationOfAKey_Wins_WhicheverOverloadMadeIt()
        {
            var builder = new ContainerBuilder();
            builder.Register<IGreeter, EnglishGreeter>();
            builder.Register(typeof(IGreeter), typeof(FrenchGreeter));
            using (var container = builder.Build())
                Assert.That(container.Resolve<IGreeter>(), Is.TypeOf<FrenchGreeter>());

            builder.Register<IGreeter, EnglishGreeter>(Lifetime.Transient);
            using (var container = builder.Build())
            {
                Assert.That(container.Resolve<IGreeter>(), Is.TypeOf<EnglishGreeter>());
                Assert.That(container.Resolve<IGreeter>(), Is.Not.SameAs(container.Resolve<IGreeter>()), "the replacement's lifetime too");
            }
        }

        [Test]
        public void EachBuild_ResolvesItself_AndSeesOnlyWhatWasRegisteredBeforeIt()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dep>();
            using var first = builder.Build();
            builder.Register<OtherDep>();
            using var second = builder.Build();

            Assert.That(first.Resolve<IContainer>(), Is.SameAs(first));
            Assert.That(second.Resolve<IContainer>(), Is.SameAs(second));
            Assert.That(first.IsRegistered<OtherDep>(), Is.False);
            Assert.That(second.IsRegistered<OtherDep>(), Is.True);
            Assert.That(second.Resolve<Dep>(), Is.Not.SameAs(first.Resolve<Dep>()));
        }

        [Test]
        public void AnIContainerTheCallerRegistered_IsNotReplacedByTheSelfRegistration()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dep>();
            using var other = builder.Build();

            var builder2 = new ContainerBuilder();
            builder2.RegisterInstance<IContainer>(other);
            using var container = builder2.Build();

            Assert.That(container.Resolve<IContainer>(), Is.SameAs(other));
        }
        // The spare argument array a reflection construction keeps for the next one holds no
        // argument past the construction: a transient dependency the built object did not keep
        // is collectable once the resolve returns, in the container and in a scope registration.
        public sealed class SpareArgDep { }
        public sealed class SpareArgUser { public SpareArgUser(SpareArgDep dep) { s_lastSpareArg = new WeakReference(dep); } }
        public sealed class SpareArgScopeUser { public SpareArgScopeUser(SpareArgDep dep) { s_lastSpareArg = new WeakReference(dep); } }
        private static WeakReference s_lastSpareArg;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static WeakReference ResolveAndForget<T>(IContainer container) where T : class
        {
            for (int i = 0; i < Warm; i++) container.Resolve<T>();
            return s_lastSpareArg;
        }

        private static void AssertCollected(WeakReference dep, string where)
        {
            for (int i = 0; i < 3 && dep.IsAlive; i++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            Assert.That(dep.IsAlive, Is.False, where + ": the last dependency is not kept alive by the spare argument array");
        }

        [Test]
        public void WithoutCompiledDynamicCode_TheSpareArgumentArray_KeepsNoDependencyAlive()
        {
            SimulateNoDynamicCode(true);
            try
            {
                var builder = new ContainerBuilder();
                builder.Register<SpareArgDep>(Lifetime.Transient);
                builder.Register<SpareArgUser>(Lifetime.Transient);
                using var root = builder.Build();
                AssertCollected(ResolveAndForget<SpareArgUser>(root), "container");

                using var scope = root.CreateScope(s => s.Register<SpareArgScopeUser>(Lifetime.Transient));
                AssertCollected(ResolveAndForget<SpareArgScopeUser>(scope), "scope registration");
            }
            finally
            {
                s_lastSpareArg = null;
                SimulateNoDynamicCode(false);
            }
        }
    }
}
