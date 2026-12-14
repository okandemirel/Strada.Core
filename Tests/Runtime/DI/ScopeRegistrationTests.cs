using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// CreateScope(Action&lt;IScopeBuilder&gt;): registrations that live and die with one scope.
    /// A scoped local is one instance per scope, released with the scope in reverse order of
    /// acquisition, together with the parent's scoped instances; a local is visible to that
    /// scope only and may not hide a parent registration.
    /// </summary>
    [TestFixture]
    public class ScopeRegistrationTests
    {
        public interface IGreeter { string Name { get; } }
        public sealed class Greeter : IGreeter { public string Name => "local"; }
        public sealed class Root { }
        public sealed class Local { }
        public sealed class UsesRootAndLocal
        {
            public readonly Root Root; public readonly Local Local;
            public UsesRootAndLocal(Root root, Local local) { Root = root; Local = local; }
        }
        public sealed class NeedsMissing { public NeedsMissing(Missing m) { } }
        public sealed class Missing { }
        public sealed class CycleA { public CycleA(CycleB b) { } }
        public sealed class CycleB { public CycleB(CycleA a) { } }

        public static readonly List<string> Released = new List<string>();
        public sealed class ParentScoped : IDisposable { public void Dispose() => Released.Add("parent-scoped"); }
        public sealed class LocalOnParent : IDisposable
        {
            public readonly ParentScoped Dep;
            public LocalOnParent(ParentScoped dep) { Dep = dep; }
            public void Dispose() => Released.Add("local");
        }
        public sealed class LocalDisposable : IDisposable { public bool Disposed; public void Dispose() => Disposed = true; }

        [SetUp]
        public void SetUp() => Released.Clear();

        static IContainer Build(Action<ContainerBuilder> configure = null)
        {
            var b = new ContainerBuilder();
            configure?.Invoke(b);
            return b.Build();
        }

        [Test]
        public void ScopedLocal_IsOneInstancePerScope()
        {
            using var container = Build();
            Local first, second;
            using (var scope = container.CreateScope(s => s.Register<Local>()))
            {
                first = scope.Resolve<Local>();
                Assert.AreSame(first, scope.Resolve<Local>(), "one instance within a scope");
            }
            using (var scope = container.CreateScope(s => s.Register<Local>()))
                second = scope.Resolve<Local>();
            Assert.AreNotSame(first, second, "each scope builds its own");
        }

        [Test]
        public void TransientLocal_IsNewOnEveryResolve()
        {
            using var container = Build();
            using var scope = container.CreateScope(s => s.Register<Local>(Lifetime.Transient));
            Assert.AreNotSame(scope.Resolve<Local>(), scope.Resolve<Local>());
        }

        [Test]
        public void InterfaceInstanceAndFactoryRegistrations_Resolve()
        {
            using var container = Build(b => b.Register<Root>());
            var instance = new Local();
            using var scope = container.CreateScope(s => s
                .Register<IGreeter, Greeter>()
                .RegisterInstance(instance)
                .RegisterFactory(c => new UsesRootAndLocal(c.Resolve<Root>(), c.Resolve<Local>())));

            Assert.AreEqual("local", scope.Resolve<IGreeter>().Name);
            Assert.AreSame(instance, scope.Resolve<Local>());
            var built = scope.Resolve<UsesRootAndLocal>();
            Assert.AreSame(instance, built.Local, "a factory is handed the scope, so it sees the scope's locals");
            Assert.AreSame(container.Resolve<Root>(), built.Root, "and the parent's singletons");
            Assert.AreSame(built, scope.Resolve<UsesRootAndLocal>(), "a factory registration is scoped by default");
        }

        [Test]
        public void ConstructorDependencies_ComeFromTheParentAndFromOtherLocals()
        {
            using var container = Build(b => b.Register<Root>());
            using var scope = container.CreateScope(s => s.Register<Local>().Register<UsesRootAndLocal>());

            var x = scope.Resolve<UsesRootAndLocal>();
            Assert.AreSame(container.Resolve<Root>(), x.Root);
            Assert.AreSame(scope.Resolve<Local>(), x.Local);
            // Enough resolves in fresh scopes to pass the point where the constructor call is compiled.
            for (int i = 0; i < 8; i++)
                using (var s2 = container.CreateScope(s => s.Register<Local>().Register<UsesRootAndLocal>()))
                    Assert.AreSame(s2.Resolve<Local>(), s2.Resolve<UsesRootAndLocal>().Local, $"scope {i}");
        }

        [Test]
        public void Dispose_ReleasesLocalsAndParentScopedInstances_InReverseAcquisitionOrder()
        {
            using var container = Build(b => b.Register<ParentScoped>(Lifetime.Scoped));
            var scope = container.CreateScope(s => s.Register<LocalOnParent>());
            var local = scope.Resolve<LocalOnParent>();   // acquires ParentScoped first, then itself
            Assert.AreSame(scope.Resolve<ParentScoped>(), local.Dep);

            scope.Dispose();

            CollectionAssert.AreEqual(new[] { "local", "parent-scoped" }, Released, "the dependent goes before its dependency");
            Assert.Throws<ObjectDisposedException>(() => scope.Resolve<LocalOnParent>());
        }

        [Test]
        public void ARegisteredInstance_IsDisposedWithTheScope()
        {
            // As the container disposes instances registered on it: the scope owns what it is handed.
            using var container = Build();
            var given = new LocalDisposable();
            var scope = container.CreateScope(s => s.RegisterInstance(given));
            Assert.AreSame(given, scope.Resolve<LocalDisposable>());

            scope.Dispose();

            Assert.IsTrue(given.Disposed);
        }

        public interface IAlias { }
        public sealed class Counted : IAlias, IDisposable
        {
            public int Disposals;
            public void Dispose() => Disposals++;
        }
        public interface IShared { }
        public sealed class Shared : IShared, IDisposable
        {
            public bool Disposed;
            public void Dispose() { Disposed = true; Released.Add("shared"); }
        }
        public sealed class UsesShared : IDisposable
        {
            public readonly Shared Dep;
            public bool SawDependencyDisposed;
            public UsesShared(Shared dep) { Dep = dep; }
            public void Dispose() { SawDependencyDisposed = Dep.Disposed; Released.Add("consumer"); }
        }
        public interface IRootAlias { }
        public sealed class RootSingleton : IRootAlias, IDisposable
        {
            public int Disposals;
            public void Dispose() => Disposals++;
        }

        [Test]
        public void OneInstanceRegisteredUnderTwoKeys_IsDisposedOnce()
        {
            // Review #7: the scope owns it once, as the root container does.
            using var container = Build();
            var given = new Counted();
            var scope = container.CreateScope(s => s.RegisterInstance(given).RegisterInstance<IAlias>(given));
            Assert.AreSame(scope.Resolve<Counted>(), scope.Resolve<IAlias>());

            scope.Dispose();

            Assert.AreEqual(1, given.Disposals);
        }

        [Test]
        public void AForwardingFactory_ReleasesTheSharedInstanceOnce_AfterItsDependents()
        {
            // Shared is acquired first, UsesShared on top of it, then IShared forwards to the same
            // Shared and is acquired last. Released once, at its first acquisition: UsesShared
            // goes before it and still sees it alive.
            using var container = Build();
            var scope = container.CreateScope(s => s
                .Register<Shared>()
                .Register<UsesShared>()
                .RegisterFactory<IShared>(c => c.Resolve<Shared>()));
            var shared = scope.Resolve<Shared>();
            var user = scope.Resolve<UsesShared>();
            Assert.AreSame(shared, scope.Resolve<IShared>());

            scope.Dispose();

            CollectionAssert.AreEqual(new[] { "consumer", "shared" }, Released, "each released once, the dependent first");
            Assert.IsFalse(user.SawDependencyDisposed, "the dependency was released before its dependent");
        }

        [Test]
        public void AFactoryForwardingToARootSingleton_DoesNotTakeItsOwnership()
        {
            // Review round 2, B1: only what the scope created or was handed is the scope's. A
            // root singleton returned through a scope factory stays the root's: alive after the
            // scope, released once by the root.
            var container = Build(b => b.Register<RootSingleton>(Lifetime.Singleton));
            var singleton = container.Resolve<RootSingleton>();
            var scope = container.CreateScope(s => s.RegisterFactory<IRootAlias>(c => c.Resolve<RootSingleton>()));
            Assert.AreSame(singleton, scope.Resolve<IRootAlias>());

            scope.Dispose();
            Assert.AreEqual(0, singleton.Disposals, "the scope released the root's singleton");
            Assert.AreSame(singleton, container.Resolve<RootSingleton>());

            container.Dispose();
            Assert.AreEqual(1, singleton.Disposals);
        }

        [Test]
        public void ADisposedAsyncScope_RefusesAConfiguredChild_AsItRefusesAPlainOne()
        {
            // Review #8: the extension used to go around the async scope to its root.
            using var container = Build();
            var async = new AsyncScopeBuilder(container).BuildAsync().AsTask().GetAwaiter().GetResult();
            async.Dispose();

            Assert.Throws<ObjectDisposedException>(() => async.CreateScope());
            Assert.Throws<ObjectDisposedException>(() => async.CreateScope(s => s.Register<Local>()));
        }

        [Test]
        public void DisposingTheContainer_ReleasesAnOutstandingScopesLocals()
        {
            var container = Build();
            var scope = container.CreateScope(s => s.Register<LocalDisposable>());
            var local = scope.Resolve<LocalDisposable>();

            container.Dispose();

            Assert.IsTrue(local.Disposed);
        }

        [Test]
        public void Locals_AreVisibleToTheirScopeOnly()
        {
            using var container = Build();
            using var scope = container.CreateScope(s => s.Register<Local>());
            using var sibling = container.CreateScope();
            using var child = scope.CreateScope();

            Assert.IsTrue(scope.IsRegistered<Local>());
            Assert.IsTrue(scope.IsRegistered(typeof(Local)));
            Assert.IsTrue(scope.TryResolve<Local>(out var found) && found != null);
            Assert.IsFalse(container.IsRegistered<Local>());
            Assert.IsFalse(sibling.IsRegistered<Local>());
            Assert.IsFalse(child.IsRegistered<Local>(), "a child scope is rooted at the container, as before; locals are not inherited");
            Assert.IsFalse(sibling.TryResolve<Local>(out _));
            Assert.Throws<InvalidOperationException>(() => container.Resolve<Local>());
        }

        [Test]
        public void ALocalMayNotHideAParentRegistration()
        {
            using var container = Build(b => b.Register<Local>());
            Assert.Throws<InvalidOperationException>(() => container.CreateScope(s => s.Register<Local>()));
        }

        [Test]
        public void SingletonLifetime_IsRefused()
        {
            using var container = Build();
            Assert.Throws<ArgumentException>(() => container.CreateScope(s => s.Register<Local>(Lifetime.Singleton)));
        }

        [Test]
        public void ABuilderKeptPastConfigure_IsSealed()
        {
            using var container = Build();
            IScopeBuilder kept = null;
            using var scope = container.CreateScope(s => { kept = s; s.Register<Local>(); });
            Assert.Throws<InvalidOperationException>(() => kept.Register<Root>());
            Assert.IsFalse(scope.IsRegistered<Root>());
        }

        [Test]
        public void AMissingDependency_FailsAtResolve_WithTheContainersMessage()
        {
            using var container = Build();
            using var scope = container.CreateScope(s => s.Register<NeedsMissing>());
            var e = Assert.Throws<InvalidOperationException>(() => scope.Resolve<NeedsMissing>());
            StringAssert.Contains("Missing", e.Message);
        }

        [Test]
        public void AConstructorCycleBetweenLocals_Throws_InsteadOfOverflowingTheStack()
        {
            using var container = Build();
            using var scope = container.CreateScope(s => s.Register<CycleA>().Register<CycleB>());
            Assert.Throws<InvalidOperationException>(() => scope.Resolve<CycleA>());
        }

        // Widget's constructor opens a second scope that registers Widget too and resolves it:
        // the same type built in two different scopes, one inside the other. Not a cycle.
        public sealed class Widget
        {
            public readonly Widget Inner;
            public Widget(NestedScopeOpener opener) { Inner = opener.Build(); }
        }
        public sealed class NestedScopeOpener
        {
            public static IContainer Root;
            public static int Depth;
            public Widget Build()
            {
                if (Depth++ > 0) return null;   // only the outer Widget opens a scope
                using var inner = Root.CreateScope(s => s.Register<Widget>());
                return inner.Resolve<Widget>();
            }
        }

        [Test]
        public void TheSameLocalTypeBuiltInANestedScopeDuringConstruction_IsNotACycle()
        {
            using var container = Build(b => b.Register<NestedScopeOpener>(Lifetime.Transient));
            NestedScopeOpener.Root = container;
            NestedScopeOpener.Depth = 0;
            using var outer = container.CreateScope(s => s.Register<Widget>());

            var widget = outer.Resolve<Widget>();

            Assert.IsNotNull(widget.Inner, "the nested scope built its own Widget");
            Assert.AreNotSame(widget, widget.Inner);
        }

        [Test]
        public void NoRegistrations_IsAnOrdinaryScope_AndNullIsRefused()
        {
            using var container = Build(b => b.Register<ParentScoped>(Lifetime.Scoped));
            using var scope = container.CreateScope(s => { });
            Assert.IsNotNull(scope.Resolve<ParentScoped>());
            Assert.Throws<ArgumentNullException>(() => container.CreateScope((Action<IScopeBuilder>)null));
        }

        [Test]
        public void TheRootConcreteTypeAndAScope_OfferTheOverloadToo()
        {
            var concrete = (Container)Build();
            using (concrete)
            {
                using var a = concrete.CreateScope(s => s.Register<Local>());
                Assert.IsNotNull(a.Resolve<Local>());
                using var parentScope = concrete.CreateScope();
                using var b = parentScope.CreateScope(s => s.Register<Local>());
                Assert.IsNotNull(b.Resolve<Local>());
                Assert.AreSame(concrete, b.Parent);
            }
        }
    }
}
