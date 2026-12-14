using System;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// Owner decision 1A (Documentation~/Decisions.md): Build() validates the whole graph in the
    /// Editor and in Development builds, and a release build skips it unless STRADA_VALIDATE is
    /// defined. ContainerBuilder.ValidateOnBuild carries that default and can be turned off, which
    /// is how the "release" build is measured inside the Editor. There is one validation path.
    /// </summary>
    [TestFixture]
    public sealed class ContainerValidateOnBuildTests
    {
        public interface IWallet { }
        public sealed class Shop { public Shop(IWallet wallet) { } }

        public sealed class CycleA { public CycleA(CycleB b) { } }
        public sealed class CycleB { public CycleB(CycleA a) { } }

        public sealed class ScopedThing { }
        public sealed class SingletonHoldingScoped { public SingletonHoldingScoped(ScopedThing scoped) { } }

        [TearDown]
        public void TearDown() => DirectFactory<Shop>.Clear();

        [Test]
        public void InTheEditor_ValidationIsOnByDefault()
        {
            Assert.That(new ContainerBuilder().ValidateOnBuild, Is.True);
        }

        [Test]
        public void Validating_RejectsACycleACaptiveAndAMissingDependency()
        {
            var cycle = new ContainerBuilder { ValidateOnBuild = true };
            cycle.Register<CycleA>();
            cycle.Register<CycleB>();
            Assert.Throws<InvalidOperationException>(() => cycle.Build());

            var captive = new ContainerBuilder { ValidateOnBuild = true };
            captive.Register<ScopedThing>(Lifetime.Scoped);
            captive.Register<SingletonHoldingScoped>();
            Assert.Throws<InvalidOperationException>(() => captive.Build());

            var missing = new ContainerBuilder { ValidateOnBuild = true };
            missing.Register<Shop>();
            Assert.Throws<InvalidOperationException>(() => missing.Build());
        }

        [Test]
        public void NotValidating_BuildsTheSameGraphs()
        {
            var cycle = new ContainerBuilder { ValidateOnBuild = false };
            cycle.Register<CycleA>();
            cycle.Register<CycleB>();
            Assert.DoesNotThrow(() => cycle.Build().Dispose());

            var captive = new ContainerBuilder { ValidateOnBuild = false };
            captive.Register<ScopedThing>(Lifetime.Scoped);
            captive.Register<SingletonHoldingScoped>();
            Assert.DoesNotThrow(() => captive.Build().Dispose());
        }

        [Test]
        public void NotValidating_AMissingDependency_FailsAtFirstResolve_WithTheBuildTimeMessage()
        {
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.Register<Shop>();
            using var container = builder.Build();

            var ex = Assert.Throws<InvalidOperationException>(() => container.Resolve<Shop>());
            Assert.That(ex.Message, Is.EqualTo("Dependency 'IWallet' not registered for 'Shop'"));
        }

        [Test]
        public void NotValidating_AGeneratedFactorysMissingDependency_FailsAtFirstResolve()
        {
            int calls = 0;
            DirectFactory<Shop>.Register(c => { calls++; return new Shop(c.Resolve<IWallet>()); });
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.Register<Shop>();
            using var container = builder.Build();

            var ex = Assert.Throws<InvalidOperationException>(() => container.Resolve<Shop>());
            // The generated factory itself ran and asked for the dependency; the reflection
            // factory would have said "Dependency 'IWallet' not registered for 'Shop'".
            Assert.That(calls, Is.EqualTo(1), "the generated factory must be the one that builds Shop");
            Assert.That(ex.Message, Is.EqualTo("Type 'IWallet' is not registered"));
        }

        // Review round 1, item 1: with validation off nothing caught a constructor cycle, and the
        // first resolve recursed until the stack overflowed, which no caller can catch.
        [TestCase(Lifetime.Singleton)]
        [TestCase(Lifetime.Transient)]
        [TestCase(Lifetime.Scoped)]
        public void NotValidating_AConstructorCycle_FailsAtResolve_WithACatchableError_EveryTime(Lifetime lifetime)
        {
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.Register<CycleA>(lifetime);
            builder.Register<CycleB>(lifetime);
            using var container = builder.Build();
            using var scope = container.CreateScope();

            // The second attempt as well: a failed first construction must not leave the
            // factory unguarded.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var ex = Assert.Throws<InvalidOperationException>(() => scope.Resolve<CycleA>());
                Assert.That(ex.Message, Does.Contain("Circular dependency"));
            }
        }

        public sealed class Leaf { }
        public sealed class UsesLeaf { public readonly Leaf Leaf; public UsesLeaf(Leaf leaf) => Leaf = leaf; }

        [Test]
        public void NotValidating_AnAcyclicGraph_StillResolves_AfterItsFirstConstruction()
        {
            var builder = new ContainerBuilder { ValidateOnBuild = false };
            builder.Register<Leaf>();
            builder.Register<UsesLeaf>(Lifetime.Transient);
            using var container = builder.Build();

            var first = container.Resolve<UsesLeaf>();
            var second = container.Resolve<UsesLeaf>();

            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(second.Leaf, Is.SameAs(first.Leaf));
        }
    }
}
