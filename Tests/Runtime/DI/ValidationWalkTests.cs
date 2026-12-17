using System;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// What ValidateOnBuild reports, word for word, and which defect it reports when a graph
    /// has several. The walk is depth-first in registration order and parameter order, cycles
    /// before captive dependencies, so the type a cycle message names is the one the walk
    /// re-enters and a missing parameter wins over a cycle only when the walk reaches it first.
    /// Pinned so that a faster walk cannot change what a broken graph tells its author.
    /// </summary>
    [TestFixture]
    public sealed class ValidationWalkTests
    {
        public sealed class CycA { public CycA(CycB b) { } }
        public sealed class CycB { public CycB(CycA a) { } }

        // A cycle behind a dependency the walk has already finished: Hub (and Leaf beneath it)
        // are done before X is entered, and X is still open when Y reaches back to it.
        public sealed class Leaf { }
        public sealed class Hub { public Hub(Leaf leaf) { } }
        public sealed class CycX { public CycX(Hub hub, CycY y) { } }
        public sealed class CycY { public CycY(Hub hub, CycX x) { } }

        public interface IMissing { }
        public sealed class MissingLastA { public MissingLastA(MissingLastB b, IMissing missing) { } }
        public sealed class MissingLastB { public MissingLastB(MissingLastA a) { } }
        public sealed class MissingFirstA { public MissingFirstA(IMissing missing, MissingFirstB b) { } }
        public sealed class MissingFirstB { public MissingFirstB(MissingFirstA a) { } }

        public sealed class ScopedThing { }
        public sealed class SingletonHoldingScoped { public SingletonHoldingScoped(ScopedThing scoped) { } }

        // A dependency reached through RegisterAlias: the walk follows the alias to its target.
        public interface IScopedService { }
        public sealed class ScopedService : IScopedService { }
        public sealed class SingletonOverAlias { public SingletonOverAlias(IScopedService service) { } }

        public interface IAliasedCycle { }
        public sealed class AliasedCycleTarget : IAliasedCycle { public AliasedCycleTarget(AliasedCycleUser user) { } }
        public sealed class AliasedCycleUser { public AliasedCycleUser(IAliasedCycle aliased) { } }

        public sealed class Shared { }
        public sealed class UserA { public UserA(Shared s) { } }
        public sealed class UserB { public UserB(Shared s, UserA a) { } }
        public sealed class UserC { public UserC(UserB b, Shared s, UserA a) { } }

        private static string BuildError(Action<ContainerBuilder> register)
        {
            var builder = new ContainerBuilder { ValidateOnBuild = true };
            register(builder);
            return Assert.Throws<InvalidOperationException>(() => builder.Build()).Message;
        }

        [Test]
        public void ACycle_NamesTheTypeTheWalkReenters_WhichFollowsRegistrationOrder()
        {
            Assert.That(BuildError(b => { b.Register<CycA>(); b.Register<CycB>(); }),
                Is.EqualTo("Circular dependency detected involving type 'CycA'"));
            Assert.That(BuildError(b => { b.Register<CycB>(); b.Register<CycA>(); }),
                Is.EqualTo("Circular dependency detected involving type 'CycB'"));
        }

        [Test]
        public void ACycle_BehindAnAlreadyValidatedDependency_IsStillFound()
        {
            Assert.That(BuildError(b =>
                {
                    b.Register<Leaf>(Lifetime.Transient);
                    b.Register<Hub>(Lifetime.Transient);
                    b.Register<CycX>(Lifetime.Transient);
                    b.Register<CycY>(Lifetime.Transient);
                }),
                Is.EqualTo("Circular dependency detected involving type 'CycX'"));
        }

        [Test]
        public void AMissingParameter_WinsOverACycle_OnlyWhenTheWalkReachesItFirst()
        {
            Assert.That(BuildError(b => { b.Register<MissingLastA>(); b.Register<MissingLastB>(); }),
                Is.EqualTo("Circular dependency detected involving type 'MissingLastA'"));
            Assert.That(BuildError(b => { b.Register<MissingFirstA>(); b.Register<MissingFirstB>(); }),
                Is.EqualTo("Dependency 'IMissing' not registered for 'MissingFirstA'"));
        }

        [Test]
        public void ACaptiveDependency_IsReportedWithItsFullMessage()
        {
            Assert.That(BuildError(b => { b.Register<ScopedThing>(Lifetime.Scoped); b.Register<SingletonHoldingScoped>(); }),
                Is.EqualTo("Captive dependency: Singleton 'SingletonHoldingScoped' cannot depend on Scoped 'ScopedThing'. " +
                           "Register the dependent as Scoped, or the dependency as Singleton."));
        }

        [Test]
        public void ACycle_IsReportedBeforeACaptiveDependency()
        {
            Assert.That(BuildError(b =>
                {
                    b.Register<ScopedThing>(Lifetime.Scoped);
                    b.Register<SingletonHoldingScoped>();
                    b.Register<CycA>();
                    b.Register<CycB>();
                }),
                Is.EqualTo("Circular dependency detected involving type 'CycA'"));
        }

        [Test]
        public void ACaptiveDependency_ThroughAnAlias_IsFound_AndNamesTheParameterType()
        {
            Assert.That(BuildError(b =>
                {
                    b.Register<ScopedService>(Lifetime.Scoped);
                    b.RegisterAlias<IScopedService, ScopedService>();
                    b.Register<SingletonOverAlias>();
                }),
                Is.EqualTo("Captive dependency: Singleton 'SingletonOverAlias' cannot depend on Scoped 'IScopedService'. " +
                           "Register the dependent as Scoped, or the dependency as Singleton."));
        }

        [Test]
        public void ACycle_ThroughAnAlias_IsFound_AndNamesTheTypeTheWalkReenters()
        {
            Assert.That(BuildError(b =>
                {
                    b.Register<AliasedCycleUser>();
                    b.Register<AliasedCycleTarget>();
                    b.RegisterAlias<IAliasedCycle, AliasedCycleTarget>();
                }),
                Is.EqualTo("Circular dependency detected involving type 'AliasedCycleUser'"));
        }

        [Test]
        public void ADependencySharedByManyTypes_ValidatesOnce_AndEveryTypeResolves_OnEachBuildOfTheBuilder()
        {
            var builder = new ContainerBuilder { ValidateOnBuild = true };
            builder.Register<UserC>(Lifetime.Transient);
            builder.Register<Shared>(Lifetime.Transient);
            builder.Register<UserB>(Lifetime.Transient);
            builder.Register<UserA>(Lifetime.Transient);
            for (int i = 0; i < 3; i++)
            {
                using (var container = builder.Build())
                {
                    Assert.That(container.Resolve<UserC>(), Is.Not.Null);
                    Assert.That(container.Resolve<UserB>(), Is.Not.Null);
                    Assert.That(container.Resolve<UserA>(), Is.Not.Null);
                }
            }
        }
    }
}
