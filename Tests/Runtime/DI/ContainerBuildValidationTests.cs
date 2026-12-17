using System;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// M01-07 / M08-04: the "dependency not registered" check lived only in the reflection
    ///   factory, so a type with a generated factory passed Build() and failed at its first
    ///   resolve. The check now runs for every type registration, whichever factory builds it.
    /// M08-04: the generator and the container chose different constructors. Both now take the
    ///   greediest public constructor and, among equally greedy ones, the first the container
    ///   can satisfy.
    /// M01-08: RegisterSelf registered the type twice, so the interface and the concrete type
    ///   resolved two different singletons.
    /// M08-05: a generated factory registered under a concrete `As` type was picked up by any
    ///   Register of that base type, which then constructed the derived class.
    /// </summary>
    [TestFixture]
    public sealed class ContainerBuildValidationTests
    {
        public interface IWallet { }

        public sealed class Shop
        {
            public Shop(IWallet wallet) { }
        }

        public sealed class Dependency { }

        public sealed class ByRefFirstTie
        {
            public readonly Dependency Dependency;
            public ByRefFirstTie(ref Dependency dependency) => Dependency = dependency;
            public ByRefFirstTie(Dependency dependency) => Dependency = dependency;
        }

        public sealed class ValueTypeFirstTie
        {
            public readonly Dependency Dependency;
            public ValueTypeFirstTie(int count) { }
            public ValueTypeFirstTie(Dependency dependency) => Dependency = dependency;
        }

        [TearDown]
        public void TearDown() => DirectFactory<Shop>.Clear();

        [Test]
        public void AGeneratedFactory_WithAnUnregisteredDependency_FailsAtBuild()
        {
            // What the generated initializer registers for [AutoRegisterSingleton] Shop.
            int calls = 0;
            DirectFactory<Shop>.Register(c => { calls++; return new Shop(c.Resolve<IWallet>()); });

            // Precondition: this registration is built by that factory, not by reflection.
            var unvalidated = new ContainerBuilder { ValidateOnBuild = false };
            unvalidated.Register<Shop>();
            using (var container = unvalidated.Build())
                Assert.Throws<InvalidOperationException>(() => container.Resolve<Shop>());
            Assert.That(calls, Is.EqualTo(1), "precondition: the generated factory is selected");

            var builder = new ContainerBuilder();
            builder.Register<Shop>();

            var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(ex.Message, Does.Contain("IWallet").And.Contain("Shop"));
            Assert.That(calls, Is.EqualTo(1), "Build() reports it without running the factory");
        }

        [Test]
        public void AReflectionFactory_WithAnUnregisteredDependency_FailsAtBuild_WithTheSameMessage()
        {
            var builder = new ContainerBuilder();
            builder.Register<Shop>();

            var ex = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(ex.Message, Is.EqualTo("Dependency 'IWallet' not registered for 'Shop'"));
        }

        [Test]
        public void AConstructorParameterOfIContainer_IsSatisfied()
        {
            var builder = new ContainerBuilder();
            builder.Register<NeedsContainer>();
            using var container = builder.Build();

            Assert.That(container.Resolve<NeedsContainer>().Container, Is.SameAs(container));
        }

        public sealed class NeedsContainer
        {
            public readonly IContainer Container;
            public NeedsContainer(IContainer container) => Container = container;
        }

        [Test]
        public void AmongEquallyGreedyConstructors_TheFirstOneTheContainerCanSatisfy_IsUsed()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();
            builder.Register<ByRefFirstTie>();
            builder.Register<ValueTypeFirstTie>();
            using var container = builder.Build();

            Assert.That(container.Resolve<ByRefFirstTie>().Dependency, Is.Not.Null);
            Assert.That(container.Resolve<ValueTypeFirstTie>().Dependency, Is.Not.Null);
        }

        public unsafe sealed class PointerFirstTie
        {
            public readonly Dependency Dependency;
            public PointerFirstTie(int* pointer) { }
            public PointerFirstTie(Dependency dependency) => Dependency = dependency;
        }

        // Review round 2, #5: the greediest constructor the container can supply, as at
        // 4f6872f. Configured(Dependency, int) cannot be supplied, so Configured(Dependency) is
        // used, by the container and by the generated factory alike.
        public sealed class Configured
        {
            public readonly Dependency Dependency;
            public readonly int Capacity;
            public Configured(Dependency dependency) => Dependency = dependency;
            public Configured(Dependency dependency, int capacity) { Dependency = dependency; Capacity = capacity; }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void TheGreediestSuppliableConstructor_IsUsed_WhenAGreedierOneTakesAValue(bool validate)
        {
            var builder = new ContainerBuilder { ValidateOnBuild = validate };
            builder.Register<Dependency>();
            builder.Register<Configured>();
            using var container = builder.Build();

            Assert.That(container.Resolve<Configured>().Dependency, Is.Not.Null);
        }

        public sealed class Copyable
        {
            public Copyable(int count, string name) { }
            public Copyable(Copyable copy) { }
        }

        [Test]
        public void ACopyConstructor_ChosenAsTheOnlySuppliableOne_IsACycle()
        {
            var validating = new ContainerBuilder { ValidateOnBuild = true };
            validating.Register<Copyable>();
            Assert.That(Assert.Throws<InvalidOperationException>(() => validating.Build()).Message, Does.Contain("ircular"));

            var unvalidated = new ContainerBuilder { ValidateOnBuild = false };
            unvalidated.Register<Copyable>();
            using var container = unvalidated.Build();
            Assert.That(Assert.Throws<InvalidOperationException>(() => container.Resolve<Copyable>()).Message, Does.Contain("ircular"));
        }

        [Test]
        public void AmongEquallyGreedyConstructors_APointerParameter_IsNotSuppliable()
        {
            // The generator skips it too: a pointer is not a reference type.
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();
            builder.Register<PointerFirstTie>();
            using var container = builder.Build();

            Assert.That(container.Resolve<PointerFirstTie>().Dependency, Is.Not.Null);
        }

        // --- M01-08 and M08-05, through the auto-binding path this assembly is scanned by -----

        private static string ThisAssembly => typeof(ContainerBuildValidationTests).Assembly.GetName().Name;

        [Test]
        public void RegisterSelf_ServesOneInstance_UnderBothKeys_AndDisposesItOnce()
        {
            ScoreBoard.Disposals = 0;
            var builder = new ContainerBuilder();
            builder.RegisterAutoBindings(new[] { ThisAssembly }, Array.Empty<string>());
            var container = builder.Build();

            var byInterface = container.Resolve<IScoreBoard>();
            var byType = container.Resolve<ScoreBoard>();
            container.Dispose();

            Assert.That(byType, Is.SameAs(byInterface));
            Assert.That(ScoreBoard.Disposals, Is.EqualTo(1));
        }

        [Test]
        public void TheGeneratedRegisterAll_RegisterSelf_ServesOneInstance_UnderBothKeys_AndDisposesItOnce()
        {
            // The other entry point: the source-generated registry this assembly gets.
            var registry = typeof(ContainerBuildValidationTests).Assembly.GetType("Strada.Generated.StradaGeneratedRegistry", throwOnError: true);
            var registerAll = registry.GetMethod("RegisterAll", new[] { typeof(IContainerBuilder) });
            Assert.That(registerAll, Is.Not.Null);

            ScoreBoard.Disposals = 0;
            var builder = new ContainerBuilder();
            registerAll.Invoke(null, new object[] { builder });
            var container = builder.Build();

            var byInterface = container.Resolve<IScoreBoard>();
            var byType = container.Resolve<ScoreBoard>();
            container.Dispose();

            Assert.That(byType, Is.SameAs(byInterface));
            Assert.That(ScoreBoard.Disposals, Is.EqualTo(1));
        }

        [Test]
        public void AConcreteAsType_DoesNotHijackThatTypesOwnRegistration()
        {
            // Precondition: the generated initializer has registered FancyShape's factory, so
            // the case below is the one M08-05 is about and not a container with no factories.
            var initializer = typeof(ContainerBuildValidationTests).Assembly.GetType("Strada.Generated.StradaGeneratedInitializer", throwOnError: true);
            initializer.GetMethod("Initialize", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public).Invoke(null, null);
            var get = typeof(DirectFactory<FancyShape>).GetMethod("Get", BindingFlags.Static | BindingFlags.NonPublic);
            Assert.That(get.Invoke(null, null), Is.Not.Null, "the generated initializer registers FancyShape's factory");

            var builder = new ContainerBuilder();
            builder.Register<PlainShape>();
            using var container = builder.Build();

            Assert.That(container.Resolve<PlainShape>().GetType(), Is.EqualTo(typeof(PlainShape)));
        }

        // M10-56: a value type has no type id below int.MaxValue, so a registration under one
        // reached Build() and sized its index table from int.MaxValue. It is refused at the
        // call, as RegisterInstance(Type, object) already refuses one.
        [Test]
        public void RegisterByType_UnderAValueType_IsRefusedAtTheCall_AndTheBuilderStillBuilds()
        {
            var builder = new ContainerBuilder();
            builder.Register<Dependency>();

            Assert.Throws<ArgumentException>(() => builder.Register(typeof(int), typeof(int)));

            using var container = builder.Build();
            Assert.That(container.Resolve<Dependency>(), Is.Not.Null);
        }
    }

    public interface IScoreBoard { }

    [AutoRegisterSingleton(As = typeof(IScoreBoard), RegisterSelf = true)]
    public sealed class ScoreBoard : IScoreBoard, IDisposable
    {
        public static int Disposals;
        public void Dispose() => Disposals++;
    }

    public class PlainShape { }

    [AutoRegisterSingleton(As = typeof(PlainShape))]
    public sealed class FancyShape : PlainShape { }
}
