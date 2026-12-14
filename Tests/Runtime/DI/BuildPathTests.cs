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
            Assert.That(activator, Is.Not.Null, "Consumer's call is compiled after Warm constructions");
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
            Assert.That(CompilationsOf(typeof(Consumer)), Is.EqualTo(1));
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
            Assert.That(ActivatorOf(typeof(Machine)), Is.Not.Null, "Machine's call is compiled");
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
            Assert.That(ActivatorOf(typeof(Raced)), Is.Not.Null);
            Assert.That(CompilationsOf(typeof(Raced)), Is.EqualTo(1));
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
            Assert.That(ActivatorOf(implementation), Is.Not.Null, "built through the compiled call");
        }

        // A constructor that throws surfaces as it did before compiled calls were shared: as
        // the TargetInvocationException a reflection call raises, with the constructor's own
        // exception inside, whether or not the type's call is compiled yet.
        private static bool s_fail;
        public sealed class FragileCold { public FragileCold(Dep dep) { if (s_fail) throw new ArgumentException("cold"); } }
        public sealed class FragileEmitted { public FragileEmitted(Dep dep) { if (s_fail) throw new ArgumentException("emitted"); } }
        public sealed class FragileExpression { public FragileExpression(Dep dep) { if (s_fail) throw new ArgumentException("expression"); } }

        private static IContainer FragileContainer<T>(Lifetime lifetime) where T : class
        {
            var builder = new ContainerBuilder();
            builder.Register<Dep>();
            builder.Register<T>(lifetime);
            return builder.Build();
        }

        private static void AssertWrapped<T>(IContainer container) where T : class
        {
            var ex = Assert.Throws<TargetInvocationException>(() => container.Resolve<T>());
            Assert.That(ex.InnerException, Is.TypeOf<ArgumentException>());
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
                Assert.That(ActivatorOf(typeof(T)), Is.Not.Null);

                // A transient resolved on its compiled call already (the steady-state path).
                using var transient = FragileContainer<T>(Lifetime.Transient);
                for (int i = 0; i < Warm; i++) transient.Resolve<T>();

                s_fail = true;
                using (var next = FragileContainer<T>(Lifetime.Singleton)) AssertWrapped<T>(next);
                AssertWrapped<T>(transient);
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
    }
}
