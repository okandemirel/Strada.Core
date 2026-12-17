using System;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.Modules;

namespace Strada.Core.Tests.Tests.Runtime.Modules
{
    /// <summary>
    /// DI-01: ModuleBuilder.RegisterFactory cached the first IServiceLocator it built, so a
    /// factory invoked from a later scope resolved its dependencies from the first scope —
    /// two scopes shared one set of scoped services, and once the first scope was disposed
    /// every new scope's factory threw ObjectDisposedException.
    /// </summary>
    [TestFixture]
    public class ModuleBuilderFactoryScopeTests
    {
        public sealed class ScopedDependency { }

        public sealed class Consumer
        {
            public ScopedDependency Dependency;
        }

        private static IContainer BuildWithFactory(Lifetime consumerLifetime)
        {
            var containerBuilder = new ContainerBuilder();
            var modules = new ModuleBuilder(containerBuilder);

            modules.Register<ScopedDependency>(Lifetime.Scoped);
            modules.RegisterFactory<Consumer>(
                services => new Consumer { Dependency = services.Get<ScopedDependency>() },
                consumerLifetime);

            return containerBuilder.Build();
        }

        [Test]
        public void ScopedFactory_ResolvesDependenciesFromItsOwnScope()
        {
            using var container = BuildWithFactory(Lifetime.Scoped);
            using var first = container.CreateScope();
            using var second = container.CreateScope();

            var consumerInFirst = first.Resolve<Consumer>();
            var consumerInSecond = second.Resolve<Consumer>();

            Assert.AreSame(first.Resolve<ScopedDependency>(), consumerInFirst.Dependency,
                "the first scope's consumer must hold the first scope's dependency");
            Assert.AreSame(second.Resolve<ScopedDependency>(), consumerInSecond.Dependency,
                "the second scope's consumer must hold the second scope's dependency");
            Assert.AreNotSame(consumerInFirst.Dependency, consumerInSecond.Dependency,
                "two scopes must not share a scoped dependency through a module factory");
        }

        [Test]
        public void ScopedFactory_StillResolves_AfterAnEarlierScopeWasDisposed()
        {
            using var container = BuildWithFactory(Lifetime.Scoped);

            var first = container.CreateScope();
            first.Resolve<Consumer>();
            first.Dispose();

            using var later = container.CreateScope();
            Consumer consumer = null;
            Assert.DoesNotThrow(() => consumer = later.Resolve<Consumer>(),
                "a new scope must not resolve through the disposed first scope");
            Assert.AreSame(later.Resolve<ScopedDependency>(), consumer.Dependency);
        }

        [Test]
        public void TransientFactory_ResolvesDependenciesFromTheResolvingScope()
        {
            using var container = BuildWithFactory(Lifetime.Transient);
            using var first = container.CreateScope();
            using var second = container.CreateScope();

            var a = first.Resolve<Consumer>();
            var b = second.Resolve<Consumer>();

            Assert.AreNotSame(a, b);
            Assert.AreSame(first.Resolve<ScopedDependency>(), a.Dependency);
            Assert.AreSame(second.Resolve<ScopedDependency>(), b.Dependency);
        }
    }
}
