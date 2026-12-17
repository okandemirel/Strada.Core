using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.Modules;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// Faz 12: a type registered with a plain closed Register&lt;T&gt; gets a source-generated
    /// constructor call (GeneratedConstructors), which the container uses where it would otherwise
    /// call ConstructorInfo.Invoke: for good on a runtime without compiled dynamic code (IL2CPP,
    /// simulated here), and for the constructions before a call is compiled elsewhere. Only the
    /// call is replaced, so every observable behaviour must be the reflection path's: the same
    /// constructor, the same arguments, the same exceptions and messages, member injection,
    /// [PostConstruct], scopes and lifetimes. A type the generator skips stays on reflection.
    /// </summary>
    /// <remarks>
    /// Every type below is registered in this file with a plain generic registration call, which
    /// is what makes the generator see it. Whether a construction went through the generated
    /// call is read from the stack the constructor runs on.
    /// </remarks>
    [TestFixture]
    public sealed class GeneratedConstructorTests
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static readonly Type PlanType = typeof(Container).GetNestedType("ConstructorPlan", BindingFlags.NonPublic);
        private static object PlanOf(Type type) => PlanType.GetMethod("For", Any).Invoke(null, new object[] { type });
        private static Delegate GeneratedOf(Type type) => (Delegate)PlanType.GetProperty("Generated", Any).GetValue(PlanOf(type));
        private static ConstructorInfo BestConstructorOf(Type type) => (ConstructorInfo)typeof(Container).GetMethod("GetBestConstructor", Any).Invoke(null, new object[] { type });
        private static void SimulateNoDynamicCode(bool on) => PlanType.GetField("SimulateNoDynamicCodeForTests", Any).SetValue(null, on);

        // The class the generator emitted into this test assembly.
        private static readonly Type Generated = typeof(GeneratedConstructorTests).Assembly.GetTypes()
            .SingleOrDefault(t => t.Namespace != null && t.Namespace.StartsWith("StradaGeneratedConstructors_", StringComparison.Ordinal) && t.Name == "Calls");

        private const string GeneratedFrame = "StradaGeneratedConstructors_";
        private const string ReflectionFrame = "RuntimeConstructorInfo";

        private bool _wasInitialized;

        [OneTimeSetUp]
        public void ArmTheInitializer()
        {
            Assert.That(Generated, Is.Not.Null, "the generator must emit constructor calls for this assembly's plain registrations");
            // In a player and in Play Mode the initializer runs on load; an Edit Mode run has to
            // call it. Restored afterwards, so the tests that follow see what they would have.
            _wasInitialized = (bool)Generated.GetField("_initialized", Any).GetValue(null);
            Initialize();
        }

        [OneTimeTearDown]
        public void RestoreTheInitializer()
        {
            SimulateNoDynamicCode(false);
            if (!_wasInitialized) Generated.GetMethod("Reset", Any).Invoke(null, null);
            else Initialize();
        }

        private static void Initialize() => Generated.GetMethod("Initialize", Any).Invoke(null, null);

        private static void Reset() => Generated.GetMethod("Reset", Any).Invoke(null, null);

        [Test]
        public void TheInitializer_RunsOnLoad_ThroughUnitysAttribute()
        {
            var initialize = Generated.GetMethod("Initialize", Any);
            Assert.That(initialize.IsDefined(typeof(UnityEngine.RuntimeInitializeOnLoadMethodAttribute), false), Is.True);
            var attribute = (UnityEngine.RuntimeInitializeOnLoadMethodAttribute)initialize.GetCustomAttributes(typeof(UnityEngine.RuntimeInitializeOnLoadMethodAttribute), false)[0];
            Assert.That(attribute.loadType, Is.EqualTo(UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration));
        }

        [SetUp]
        public void SetUp()
        {
            // Every construction then takes the path an IL2CPP player takes for good.
            SimulateNoDynamicCode(true);
            Initialize();
        }

        [TearDown]
        public void TearDown() => SimulateNoDynamicCode(false);

        // ---- types ---------------------------------------------------------------------------

        public sealed class Leaf { public readonly string Stack = Environment.StackTrace; }
        public sealed class Mid { public readonly Leaf Leaf; public readonly string Stack = Environment.StackTrace; public Mid(Leaf leaf) { Leaf = leaf; } }
        public sealed class Top
        {
            public readonly Mid Mid; public readonly Leaf Leaf; public readonly string Stack = Environment.StackTrace;
            public Top(Mid mid, Leaf leaf) { Mid = mid; Leaf = leaf; }
        }

        public sealed class Other { }

        /// <summary>Several public constructors: the container takes the greediest one it can supply, and ignores [Inject] on a constructor.</summary>
        public sealed class Multi
        {
            public readonly string Chosen;
            public readonly string Stack = Environment.StackTrace;
            public Multi() { Chosen = "()"; }
            [Inject] public Multi(Leaf leaf) { Chosen = "(Leaf)"; }
            public Multi(Leaf leaf, Other other) { Chosen = "(Leaf, Other)"; }
            public Multi(Leaf leaf, Other other, int count) { Chosen = "(Leaf, Other, int)"; }
        }

        /// <summary>Two equally greedy constructors: the container takes the first declared.</summary>
        public sealed class Tie
        {
            public readonly string Chosen;
            public Tie(Other other) { Chosen = "(Other)"; }
            public Tie(Leaf leaf) { Chosen = "(Leaf)"; }
        }

        private static Exception s_thrown;
        public sealed class Throws
        {
            public Throws(Leaf leaf) { throw s_thrown = new InvalidOperationException("thrown by the constructor"); }
        }
        public sealed class DependsOnThrows { public DependsOnThrows(Throws throws) { } }
        [AutoRegisterTransient]
        public sealed class AutoThrows
        {
            // Parameterless and quiet unless armed: other suites auto-register this assembly's
            // attributed types and must be able to build and resolve it.
            internal static bool Armed;
            public AutoThrows() { if (Armed) throw s_thrown = new InvalidOperationException("thrown by an auto-registered constructor"); }
        }
        /// <summary>An auto-registered type whose auto-registered dependency throws when armed.</summary>
        [AutoRegisterTransient]
        public sealed class AutoOverAutoThrows { public AutoOverAutoThrows(AutoThrows inner) { } }

        public interface IWallet { }
        public sealed class Shop { public Shop(IWallet wallet) { } }

        public sealed class Injected
        {
            [Inject] public Leaf Field;
            public bool PostConstructSawTheField;
            public readonly string Stack = Environment.StackTrace;
            [PostConstruct] private void Ready() => PostConstructSawTheField = Field != null;
        }

        public sealed class Disposable : IDisposable
        {
            public int Disposals;
            public readonly string Stack = Environment.StackTrace;
            public void Dispose() => Disposals++;
        }

        public sealed class ScopeLocal { public readonly string Stack = Environment.StackTrace; }
        public sealed class InScope
        {
            public readonly ScopeLocal Local; public readonly Leaf Leaf; public readonly string Stack = Environment.StackTrace;
            public InScope(ScopeLocal local, Leaf leaf) { Local = local; Leaf = leaf; }
        }

        // Skipped by the generator: a private nested type cannot be named from the generated file,
        // a generic type is never emitted, and a constructor whose only parameter is a value type
        // cannot be supplied.
        private sealed class Hidden { public readonly string Stack = Environment.StackTrace; }
        public sealed class Box<T> where T : class { public readonly string Stack = Environment.StackTrace; public Box(T item) { } }
        public sealed class Counter { public Counter(int start) { } }
        // Registered only by runtime Type, which the generator cannot see.
        public sealed class ByTypeOnly { public readonly string Stack = Environment.StackTrace; }

        // For the signature check: no plain registration of this type exists anywhere, so only
        // the calls this file registers by hand can reach it.
        public sealed class Manual
        {
            public readonly string Stack = Environment.StackTrace;
            public Manual() { }
        }

        // Only the calls registered by hand below reach these: none is registered plainly.
        public sealed class OneArg { public readonly string Stack = Environment.StackTrace; public OneArg(Leaf leaf) { } }
        public sealed class RaceSet { public readonly string Stack = Environment.StackTrace; }
        public sealed class RaceRemove { public readonly string Stack = Environment.StackTrace; }
        public sealed class Copied { public readonly string Stack = Environment.StackTrace; public Copied(Leaf leaf) { } }

        // A parameter whose type can hold Type.Missing: reflection treats that value as "use the
        // default", a typed call would pass it through. Registered plainly, so the generator emits them.
        public sealed class TakesOptional { public readonly object Value; public readonly string Stack = Environment.StackTrace; public TakesOptional(object value = null) { Value = value; } }
        public sealed class TakesObject { public readonly object Value; public TakesObject(object value) { Value = value; } }

        // ---- the generated call is used --------------------------------------------------------

        private static ContainerBuilder Chain(Lifetime lifetime)
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>(lifetime);
            builder.Register<Mid>(lifetime);
            builder.Register<Top>(lifetime);
            return builder;
        }

        private static void AssertGenerated(string stack, string what)
        {
            Assert.That(stack, Does.Contain(GeneratedFrame), what + " must be built by the generated call");
            Assert.That(stack, Does.Not.Contain(ReflectionFrame), what + " must not be built by ConstructorInfo.Invoke");
        }

        private static void AssertReflected(string stack, string what)
        {
            Assert.That(stack, Does.Not.Contain(GeneratedFrame), what + " must not be built by a generated call");
            Assert.That(stack, Does.Contain(ReflectionFrame), what + " must be built by ConstructorInfo.Invoke");
        }

        [TestCase(Lifetime.Transient)]
        [TestCase(Lifetime.Singleton)]
        public void APlainRegistration_IsBuiltByTheGeneratedCall_WithTheContainersOwnArguments(Lifetime lifetime)
        {
            using var container = Chain(lifetime).Build();
            for (int i = 0; i < 10; i++)
            {
                var top = container.Resolve<Top>();
                AssertGenerated(top.Stack, "Top");
                AssertGenerated(top.Mid.Stack, "Mid");
                AssertGenerated(top.Leaf.Stack, "Leaf");
                if (lifetime == Lifetime.Singleton)
                {
                    Assert.That(top, Is.SameAs(container.Resolve<Top>()));
                    Assert.That(top.Leaf, Is.SameAs(container.Resolve<Leaf>()));
                    Assert.That(top.Mid.Leaf, Is.SameAs(top.Leaf));
                }
                else
                {
                    Assert.That(top, Is.Not.SameAs(container.Resolve<Top>()));
                }
            }
            Assert.That(GeneratedOf(typeof(Top)), Is.Not.Null);
        }

        [Test]
        public void ARegistrationUnderAnInterface_IsBuiltByTheImplementationsGeneratedCall()
        {
            var builder = new ContainerBuilder();
            builder.Register<IDisposable, Disposable>(Lifetime.Transient);
            using var container = builder.Build();
            AssertGenerated(((Disposable)container.Resolve<IDisposable>()).Stack, "Disposable under IDisposable");
        }

        [Test]
        public void ARegisteredInstanceDependency_IsPassedAsTheContainerPassesIt()
        {
            var leaf = new Leaf();
            var builder = new ContainerBuilder();
            builder.RegisterInstance(leaf);
            builder.Register<Mid>(Lifetime.Transient);
            using var container = builder.Build();
            var mid = container.Resolve<Mid>();
            Assert.That(mid.Leaf, Is.SameAs(leaf));
            AssertGenerated(mid.Stack, "Mid");
        }

        // ---- constructor selection is the container's ------------------------------------------

        [Test]
        public void SeveralConstructors_TheGeneratedCallIsToTheConstructorTheContainerChooses()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>();
            builder.Register<Other>();
            builder.Register<Multi>(Lifetime.Transient);
            using var container = builder.Build();

            var best = BestConstructorOf(typeof(Multi));
            Assert.That(best.GetParameters().Select(p => p.ParameterType), Is.EqualTo(new[] { typeof(Leaf), typeof(Other) }),
                "precondition: the container's rule picks the greediest suppliable constructor and ignores [Inject] on one");
            Assert.That(GeneratedOf(typeof(Multi)), Is.Not.Null, "the generator chose the same constructor, so the container took its call");

            var multi = container.Resolve<Multi>();
            Assert.That(multi.Chosen, Is.EqualTo("(Leaf, Other)"));
            AssertGenerated(multi.Stack, "Multi");
        }

        [Test]
        public void EquallyGreedyConstructors_TheGeneratedCallIsToTheFirstDeclared_AsTheContainersIs()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>();
            builder.Register<Other>();
            builder.Register<Tie>(Lifetime.Transient);
            using var container = builder.Build();

            Assert.That(BestConstructorOf(typeof(Tie)).GetParameters().Single().ParameterType, Is.EqualTo(typeof(Other)));
            Assert.That(GeneratedOf(typeof(Tie)), Is.Not.Null);
            Assert.That(container.Resolve<Tie>().Chosen, Is.EqualTo("(Other)"));
        }

        [Test]
        public void ACallForAnyOtherConstructor_IsIgnored_AndTheTypeStaysOnReflection()
        {
            try
            {
                // Manual's constructor takes nothing; a call claiming a Leaf parameter is not its call.
                int calls = 0;
                GeneratedConstructors.Register(typeof(Manual), a => { calls++; return new Manual(); }, typeof(Leaf));
                var builder = new ContainerBuilder();
                builder.Register(typeof(Manual), typeof(Manual), Lifetime.Transient);
                using (var container = builder.Build())
                {
                    Assert.That(GeneratedOf(typeof(Manual)), Is.Null);
                    AssertReflected(((Manual)container.Resolve(typeof(Manual))).Stack, "Manual");
                    Assert.That(calls, Is.Zero);
                }

                // The matching call, registered after the type's plan exists, is taken at once...
                GeneratedConstructors.Register(typeof(Manual), a => { calls++; return new Manual(); });
                Assert.That(GeneratedOf(typeof(Manual)), Is.Not.Null);
                var again = new ContainerBuilder();
                again.Register(typeof(Manual), typeof(Manual), Lifetime.Transient);
                using (var container = again.Build())
                {
                    container.Resolve(typeof(Manual));
                    Assert.That(calls, Is.EqualTo(1));
                }

                // ...and dropped again by Clear.
                GeneratedConstructors.Clear(typeof(Manual));
                Assert.That(GeneratedOf(typeof(Manual)), Is.Null);
            }
            finally { GeneratedConstructors.Clear(typeof(Manual)); }
        }

        [Test]
        public void ACallForAnotherConstructorOfTheSameArity_IsIgnored()
        {
            try
            {
                int calls = 0;
                GeneratedConstructors.Register(typeof(OneArg), a => { calls++; return new OneArg((Leaf)a[0]); }, typeof(Other));
                var builder = new ContainerBuilder();
                builder.Register<Leaf>();
                builder.Register(typeof(OneArg), typeof(OneArg), Lifetime.Transient);
                using var container = builder.Build();
                Assert.That(GeneratedOf(typeof(OneArg)), Is.Null);
                AssertReflected(((OneArg)container.Resolve(typeof(OneArg))).Stack, "OneArg");
                Assert.That(calls, Is.Zero);
            }
            finally { GeneratedConstructors.Clear(typeof(OneArg)); }
        }

        [Test]
        public void TheParameterTypesGiven_AreCopied_SoChangingTheArrayLaterChangesNothing()
        {
            try
            {
                int calls = 0;
                var parameters = new[] { typeof(Leaf) };
                GeneratedConstructors.Register(typeof(Copied), a => { calls++; return new Copied((Leaf)a[0]); }, parameters);
                parameters[0] = typeof(Other);
                var builder = new ContainerBuilder();
                builder.Register<Leaf>();
                builder.Register(typeof(Copied), typeof(Copied), Lifetime.Transient);
                using var container = builder.Build();
                Assert.That(((Copied)container.Resolve(typeof(Copied))).Stack, Does.Not.Contain(ReflectionFrame));
                Assert.That(calls, Is.EqualTo(1), "the call registered for (Leaf) must still be Copied's");
            }
            finally { GeneratedConstructors.Clear(typeof(Copied)); }
        }

        // The window between a plan being made and being published: a call registered or cleared
        // there (on another thread, in a player) must be what the published plan uses. The hook
        // runs in that window on this thread, which makes the interleaving deterministic.
        private static void InThePublicationWindow(Type type, Action action)
        {
            var hook = typeof(Container).Assembly.GetType("Strada.Core.DI.GeneratedConstructorTable", true).GetField("BeforePlanPublishedForTests", Any);
            Assert.That(hook, Is.Not.Null);
            Assume.That(TypeRegistryPlanIfKnown(type), Is.Null, "needs a type whose plan this domain has not made yet");
            hook.SetValue(null, (Action<Type>)(t => { if (t == type) action(); }));
            try { PlanOf(type); }
            finally { hook.SetValue(null, null); }
        }

        private static object TypeRegistryPlanIfKnown(Type type) =>
            typeof(Container).Assembly.GetType("Strada.Core.DI.TypeRegistry", true).GetMethod("PlanIfKnown", Any).Invoke(null, new object[] { type });

        [Test]
        public void ACallRegisteredWhileThePlanIsBeingPublished_IsTheOneThePlanUses()
        {
            try
            {
                int calls = 0;
                InThePublicationWindow(typeof(RaceSet), () => GeneratedConstructors.Register(typeof(RaceSet), a => { calls++; return new RaceSet(); }));
                Assert.That(GeneratedOf(typeof(RaceSet)), Is.Not.Null, "the registration made in the window was lost");
                var builder = new ContainerBuilder();
                builder.Register(typeof(RaceSet), typeof(RaceSet), Lifetime.Transient);
                using var container = builder.Build();
                Assert.That(((RaceSet)container.Resolve(typeof(RaceSet))).Stack, Does.Not.Contain(ReflectionFrame));
                Assert.That(calls, Is.EqualTo(1));
            }
            finally { GeneratedConstructors.Clear(typeof(RaceSet)); }
        }

        [Test]
        public void ACallClearedWhileThePlanIsBeingPublished_IsNotUsed()
        {
            try
            {
                GeneratedConstructors.Register(typeof(RaceRemove), a => new RaceRemove());
                InThePublicationWindow(typeof(RaceRemove), () => GeneratedConstructors.Clear(typeof(RaceRemove)));
                Assert.That(GeneratedOf(typeof(RaceRemove)), Is.Null, "the cleared call survived into the plan");
            }
            finally { GeneratedConstructors.Clear(typeof(RaceRemove)); }
        }

        [Test]
        public void TypeMissingAsAnArgument_IsHandledAsReflectionHandlesIt()
        {
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.RegisterInstance<object>(Type.Missing);
            builder.Register<TakesOptional>(Lifetime.Transient);
            builder.Register<TakesObject>(Lifetime.Transient);
            using var container = builder.Build();

            // Reflection reads Type.Missing as "use the parameter's default".
            var optional = container.Resolve<TakesOptional>();
            Assert.That(optional.Value, Is.Null, "the default, as ConstructorInfo.Invoke gives it");

            // And refuses it for a parameter with no default; the container's failure is unchanged.
            var expected = Assert.Catch(() => typeof(TakesObject).GetConstructors()[0].Invoke(new[] { Type.Missing }));
            var actual = Assert.Catch(() => container.Resolve<TakesObject>());
            Assert.That(actual.GetType(), Is.EqualTo(expected.GetType()));
            Assert.That(actual.Message, Is.EqualTo(expected.Message));
        }

        // ---- exceptions and messages are reflection's ------------------------------------------

        [Test]
        public void AThrowingConstructor_SurfacesAsTargetInvocationException_WithItsOwnExceptionInside()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>();
            builder.Register<Throws>(Lifetime.Transient);
            builder.Register<DependsOnThrows>(Lifetime.Transient);
            using var container = builder.Build();
            Assert.That(GeneratedOf(typeof(Throws)), Is.Not.Null, "precondition: Throws has a generated call");

            for (int attempt = 0; attempt < 3; attempt++)
            {
                s_thrown = null;
                var ex = Assert.Throws<TargetInvocationException>(() => container.Resolve<Throws>());
                Assert.That(ex.InnerException, Is.SameAs(s_thrown), "the constructor's own exception, inside");
                Assert.That(ex.InnerException.StackTrace, Does.Contain(GeneratedFrame), "thrown on the generated call");

                // A dependency's failure is not wrapped a second time by the dependent's call: its
                // arguments are resolved before the constructor runs, as reflection resolves them.
                s_thrown = null;
                var outer = Assert.Throws<TargetInvocationException>(() => container.Resolve<DependsOnThrows>());
                Assert.That(outer.InnerException, Is.SameAs(s_thrown));
            }
        }

        [Test]
        public void NotValidating_AMissingDependency_FailsWithTheContainersOwnMessage()
        {
            Assert.That(GeneratedConstructors_HasCallFor(typeof(Shop)), Is.True, "precondition: Shop has a generated call");
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.Register<Shop>();
            using var container = builder.Build();
            var ex = Assert.Throws<InvalidOperationException>(() => container.Resolve<Shop>());
            Assert.That(ex.Message, Is.EqualTo("Dependency 'IWallet' not registered for 'Shop'"));
        }

        private static bool GeneratedConstructors_HasCallFor(Type type) => GeneratedOf(type) != null;

        // ---- what the container adds around the call is unchanged --------------------------------

        [Test]
        public void MemberInjectionAndPostConstruct_StillRun_AfterTheGeneratedCall()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>();
            new ModuleBuilder(builder).RegisterService<Injected>();
            using var container = builder.Build();

            var injected = container.Resolve<Injected>();
            AssertGenerated(injected.Stack, "Injected");
            Assert.That(injected.Field, Is.SameAs(container.Resolve<Leaf>()), "[Inject] field filled");
            Assert.That(injected.PostConstructSawTheField, Is.True, "[PostConstruct] ran after member injection");
        }

        [Test]
        public void Disposal_IsTheContainers_AsBefore()
        {
            var builder = new ContainerBuilder();
            builder.Register<Disposable>();
            Disposable singleton;
            using (var container = builder.Build())
            {
                singleton = container.Resolve<Disposable>();
                AssertGenerated(singleton.Stack, "Disposable");
            }
            Assert.That(singleton.Disposals, Is.EqualTo(1), "a singleton the container built is disposed with it, once");

            var transient = new ContainerBuilder();
            transient.Register<Disposable>(Lifetime.Transient);
            Disposable untracked;
            using (var container = transient.Build()) untracked = container.Resolve<Disposable>();
            Assert.That(untracked.Disposals, Is.Zero, "an untracked transient is the caller's");
        }

        [Test]
        public void AScopeRegistration_IsBuiltByTheGeneratedCall_FromTheScopesOwnRegistrations()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>();
            using var container = builder.Build();
            using var scope = container.CreateScope(s =>
            {
                s.Register<ScopeLocal>();
                s.Register<InScope>(Lifetime.Transient);
            });

            var inScope = scope.Resolve<InScope>();
            AssertGenerated(inScope.Stack, "InScope");
            AssertGenerated(inScope.Local.Stack, "ScopeLocal, built parameterless in the scope");
            Assert.That(inScope.Local, Is.SameAs(scope.Resolve<ScopeLocal>()));
            Assert.That(inScope.Leaf, Is.SameAs(container.Resolve<Leaf>()));
        }

        [Test]
        public void ScopedLifetime_OnTheContainer_IsOneInstancePerScope()
        {
            using var container = Chain(Lifetime.Scoped).Build();
            using var a = container.CreateScope();
            using var b = container.CreateScope();
            var top = a.Resolve<Top>();
            AssertGenerated(top.Stack, "Top");
            Assert.That(a.Resolve<Top>(), Is.SameAs(top));
            Assert.That(b.Resolve<Top>(), Is.Not.SameAs(top));
        }

        // ---- skipped types stay on reflection ----------------------------------------------------

        [Test]
        public void APrivateNestedType_StaysOnReflection()
        {
            var builder = new ContainerBuilder();
            builder.Register<Hidden>(Lifetime.Transient);
            using var container = builder.Build();
            Assert.That(GeneratedOf(typeof(Hidden)), Is.Null);
            AssertReflected(container.Resolve<Hidden>().Stack, "Hidden");
        }

        [Test]
        public void AClosedGenericType_StaysOnReflection()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>();
            builder.Register<Box<Leaf>>(Lifetime.Transient);
            using var container = builder.Build();
            Assert.That(GeneratedOf(typeof(Box<Leaf>)), Is.Null);
            AssertReflected(container.Resolve<Box<Leaf>>().Stack, "Box<Leaf>");
        }

        [Test]
        public void AValueTypeConstructor_StaysOnReflection_AndFailsAsBefore()
        {
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.Register<Counter>(Lifetime.Transient);
            using var container = builder.Build();
            Assert.That(GeneratedOf(typeof(Counter)), Is.Null);
            var ex = Assert.Throws<InvalidOperationException>(() => container.Resolve<Counter>());
            Assert.That(ex.Message, Is.EqualTo("Dependency 'Int32' not registered for 'Counter'"));
        }

        [Test]
        public void ATypeRegisteredOnlyByRuntimeType_StaysOnReflection()
        {
            var builder = new ContainerBuilder();
            builder.Register(typeof(ByTypeOnly), typeof(ByTypeOnly), Lifetime.Transient);
            using var container = builder.Build();
            Assert.That(GeneratedOf(typeof(ByTypeOnly)), Is.Null);
            AssertReflected(((ByTypeOnly)container.Resolve(typeof(ByTypeOnly))).Stack, "ByTypeOnly");
        }

        [Test]
        public void WithoutTheGeneratedCalls_EverythingIsAsBefore_OnReflection()
        {
            Reset();
            try
            {
                Assert.That(GeneratedOf(typeof(Top)), Is.Null);
                using var container = Chain(Lifetime.Transient).Build();
                var top = container.Resolve<Top>();
                AssertReflected(top.Stack, "Top");
                AssertReflected(top.Mid.Stack, "Mid");

                var throwing = new ContainerBuilder();
                throwing.Register<Leaf>();
                throwing.Register<Throws>(Lifetime.Transient);
                using var failing = throwing.Build();
                s_thrown = null;
                var ex = Assert.Throws<TargetInvocationException>(() => failing.Resolve<Throws>());
                Assert.That(ex.InnerException, Is.SameAs(s_thrown));
            }
            finally { Initialize(); }
            Assert.That(GeneratedOf(typeof(Top)), Is.Not.Null, "Initialize registers the calls again");
        }

        // ---- the [AutoRegister] path: its generated factory wraps like every other path ----------

        private static object ResolveArmed(Func<object> resolve)
        {
            s_thrown = null;
            AutoThrows.Armed = true;
            try { return resolve(); }
            finally { AutoThrows.Armed = false; }
        }

        private static void InitializeAttributeFactories()
        {
            var initializer = typeof(GeneratedConstructorTests).Assembly.GetType("Strada.Generated.StradaGeneratedInitializer", throwOnError: true);
            initializer.GetMethod("Initialize", Any).Invoke(null, null);
        }

        [Test]
        public void AnAutoRegisteredType_KeepsItsGeneratedFactory_WhichWrapsTheConstructorsException()
        {
            // A type with an attribute-generated DirectFactory is built by that factory even
            // when it also has a generated constructor call (a plain registration of it exists
            // here). A throwing constructor surfaces as the TargetInvocationException every
            // reflection, compiled and generated-call path raises, with the original inside.
            // It used to surface unwrapped, the one path that did.
            InitializeAttributeFactories();
            var builder = new ContainerBuilder();
            builder.Register<AutoThrows>(Lifetime.Transient);
            using var container = builder.Build();

            var ex = Assert.Throws<TargetInvocationException>(() => ResolveArmed(() => container.Resolve<AutoThrows>()));
            Assert.That(s_thrown, Is.Not.Null, "the constructor ran and threw");
            Assert.That(ex.InnerException, Is.SameAs(s_thrown), "the constructor's own exception, inside");
            Assert.That(ex.InnerException.StackTrace, Does.Not.Contain(GeneratedFrame), "built by the attribute's factory, not the plain registration's call");
        }

        [Test]
        public void AnAutoRegisteredType_WhoseDependencyThrows_SurfacesTheDependencysException_WrappedOnce()
        {
            // Only the constructor call is wrapped: a dependency is resolved before it, so a
            // dependency's failure reaches the caller exactly as the container reported it, not
            // wrapped a second time by the dependent's factory.
            InitializeAttributeFactories();
            var builder = new ContainerBuilder();
            builder.Register<AutoThrows>(Lifetime.Transient);
            builder.Register<AutoOverAutoThrows>(Lifetime.Transient);
            using var container = builder.Build();

            var ex = Assert.Throws<TargetInvocationException>(() => ResolveArmed(() => container.Resolve<AutoOverAutoThrows>()));
            Assert.That(ex.InnerException, Is.SameAs(s_thrown), "one wrapper, around the dependency's own exception");
        }

        [Test]
        public void AnAutoRegisteredType_InAScope_WrapsTheConstructorsException()
        {
            InitializeAttributeFactories();
            using var root = new ContainerBuilder().Build();
            using var scope = root.CreateScope(s => s.Register<AutoThrows>(Lifetime.Transient));

            var ex = Assert.Throws<TargetInvocationException>(() => ResolveArmed(() => scope.Resolve<AutoThrows>()));
            Assert.That(ex.InnerException, Is.SameAs(s_thrown));
            Assert.That(scope.Resolve<AutoThrows>(), Is.Not.Null, "a construction after the failure");
        }

        [Test]
        public void WhereTheRuntimeCompiles_TheCompiledCallStillTakesOver()
        {
            // The Editor and Mono players compile a type's call after a few constructions; the
            // generated call only serves the ones before that, so the tiering is unchanged.
            SimulateNoDynamicCode(false);
            if (!(bool)PlanType.GetProperty("CompilesCalls", Any).GetValue(null))
                Assert.Ignore("this runtime compiles no calls");
            var builder = new ContainerBuilder();
            builder.Register<Other>(Lifetime.Transient);
            using var container = builder.Build();
            for (int i = 0; i < 8; i++) container.Resolve<Other>();
            Assert.That(PlanType.GetProperty("Activator", Any).GetValue(PlanOf(typeof(Other))), Is.Not.Null);
        }
    }
}
