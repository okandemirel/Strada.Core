using System;
using Strada.Core.DI;
using VContainer;

namespace Strada.ComparativeBench.Di
{
    /// <summary>What every container is asked to do. Each method is one operation of a scenario.</summary>
    public interface IDiAdapter : IDisposable
    {
        string Name { get; }
        /// <summary>Builds a container with the A→B→C→D chain as transients.</summary>
        void BuildTransientChain();
        /// <summary>Builds a container with the chain as singletons.</summary>
        void BuildSingletonChain();
        object ResolveA();
        /// <summary>
        /// Builds a container with 100 transient types (each depending on ServiceD). It does NOT
        /// release the previous container: <see cref="ReleaseContainer"/> does, untimed, so no
        /// adapter pays for a disposal inside the timed build.
        /// </summary>
        void BuildHundred();
        /// <summary>Disposes (or, for a container with no Dispose, drops) the current container.</summary>
        void ReleaseContainer();

        /// <summary>B1: whether a Scoped registration on the parent yields one instance per child scope.</summary>
        bool SupportsParentScoped { get; }
        /// <summary>B1 setup: parent holds ScopedDep as Scoped (plus ServiceD and the hundred transients when <paramref name="withHundred"/>).</summary>
        void PrepareParentScoped(bool withHundred);
        /// <summary>B1 op: creates a child scope, resolves the parent-registered scoped ScopedDep, disposes the scope.</summary>
        ScopedDep ScopeParentRegistered();
        /// <summary>Untimed check: two resolutions inside ONE child scope give the same instance (scoped, not transient).</summary>
        bool ScopeParentSameWithin();

        /// <summary>B2: whether a child scope can take registrations of its own.</summary>
        bool SupportsScopeRegistration { get; }
        /// <summary>B2 setup: an empty parent.</summary>
        void PrepareEmptyParent();
        /// <summary>B2 op: creates a child scope that registers ScopedDep itself, resolves it, disposes the scope.</summary>
        ScopedDep ScopeOwnRegistration();
        /// <summary>Untimed check: two resolutions inside one such scope give the same instance.</summary>
        bool ScopeOwnSameWithin();
        /// <summary>Resolves a type by its runtime Type.</summary>
        object ResolveType(Type type);
    }

    public sealed class ManualAdapter : IDiAdapter
    {
        public string Name => "Manual new()";
        public object ResolveType(Type type) => Activator.CreateInstance(type, new ServiceD());
        private bool _singleton; private ServiceA _cached;
        public void BuildTransientChain() { _singleton = false; }
        public void BuildSingletonChain() { _singleton = true; _cached = new ServiceA(new ServiceB(new ServiceC(new ServiceD()))); }
        public object ResolveA() => _singleton ? _cached : new ServiceA(new ServiceB(new ServiceC(new ServiceD())));
        public void BuildHundred() { }
        public void ReleaseContainer() { }
        public bool SupportsParentScoped => true;
        public void PrepareParentScoped(bool withHundred) { }
        public ScopedDep ScopeParentRegistered() => new ScopedDep();
        public bool ScopeParentSameWithin() => true;
        public bool SupportsScopeRegistration => true;
        public void PrepareEmptyParent() { }
        public ScopedDep ScopeOwnRegistration() => new ScopedDep();
        public bool ScopeOwnSameWithin() => true;
        public void Dispose() { }
    }

    public sealed class StradaAdapter : IDiAdapter
    {
        public string Name => "Strada";
        private IContainer _container;
        public object ResolveType(Type type) => _container.Resolve(type);
        public void BuildTransientChain()
        {
            var b = new Strada.Core.DI.ContainerBuilder();
            b.Register<ServiceD>(Strada.Core.DI.Lifetime.Transient); b.Register<ServiceC>(Strada.Core.DI.Lifetime.Transient); b.Register<ServiceB>(Strada.Core.DI.Lifetime.Transient); b.Register<ServiceA>(Strada.Core.DI.Lifetime.Transient);
            Swap(b.Build());
        }
        public void BuildSingletonChain()
        {
            var b = new Strada.Core.DI.ContainerBuilder();
            b.Register<ServiceD>(); b.Register<ServiceC>(); b.Register<ServiceB>(); b.Register<ServiceA>();
            Swap(b.Build());
        }
        public object ResolveA() => _container.Resolve<ServiceA>();
        /// <summary>
        /// The builder's ValidateOnBuild for <see cref="BuildHundred"/>. On (the default in the
        /// Editor and in Development builds) the build walks the graph for missing dependencies,
        /// cycles and captive scoped dependencies; off is what a release player does unless the
        /// project defines STRADA_VALIDATE.
        /// </summary>
        public bool ValidateOnBuild = true;
        public void BuildHundred()
        {
            var b = new Strada.Core.DI.ContainerBuilder { ValidateOnBuild = ValidateOnBuild };
            b.Register<ServiceD>(Strada.Core.DI.Lifetime.Transient);
            foreach (var t in ManyTypes.Hundred()) b.Register(t, t, Strada.Core.DI.Lifetime.Transient);
            Install(b.Build());
        }
        public void ReleaseContainer() { _container?.Dispose(); _container = null; }
        public bool SupportsParentScoped => true;
        public void PrepareParentScoped(bool withHundred)
        {
            var b = new Strada.Core.DI.ContainerBuilder();
            b.Register<ScopedDep>(Strada.Core.DI.Lifetime.Scoped);
            if (withHundred)
            {
                b.Register<ServiceD>(Strada.Core.DI.Lifetime.Transient);
                foreach (var t in ManyTypes.Hundred()) b.Register(t, t, Strada.Core.DI.Lifetime.Transient);
            }
            Swap(b.Build());
        }
        public ScopedDep ScopeParentRegistered()
        {
            using (var scope = _container.CreateScope()) return scope.Resolve<ScopedDep>();
        }
        public bool ScopeParentSameWithin()
        {
            using (var scope = _container.CreateScope()) return ReferenceEquals(scope.Resolve<ScopedDep>(), scope.Resolve<ScopedDep>());
        }
        // CreateScope(Action<IScopeBuilder>): ScopedDep is registered as Scoped inside the scope,
        // as VContainer and Reflex register it.
        public bool SupportsScopeRegistration => true;
        public void PrepareEmptyParent() => Swap(new Strada.Core.DI.ContainerBuilder().Build());
        public ScopedDep ScopeOwnRegistration()
        {
            using (var scope = _container.CreateScope(s => s.Register<ScopedDep>(Strada.Core.DI.Lifetime.Scoped))) return scope.Resolve<ScopedDep>();
        }
        public bool ScopeOwnSameWithin()
        {
            using (var scope = _container.CreateScope(s => s.Register<ScopedDep>(Strada.Core.DI.Lifetime.Scoped)))
                return ReferenceEquals(scope.Resolve<ScopedDep>(), scope.Resolve<ScopedDep>());
        }
        private void Swap(IContainer c) { _container?.Dispose(); _container = c; }
        private void Install(IContainer c) { if (_container != null) throw new InvalidOperationException("ReleaseContainer() was not called before the build"); _container = c; }
        public void Dispose() { _container?.Dispose(); _container = null; }
    }

    public sealed class VContainerAdapter : IDiAdapter
    {
        public string Name => "VContainer";
        private VContainer.IObjectResolver _resolver;
        public object ResolveType(Type type) => _resolver.Resolve(type);
        public void BuildTransientChain()
        {
            var b = new VContainer.ContainerBuilder();
            b.Register<ServiceD>(VContainer.Lifetime.Transient); b.Register<ServiceC>(VContainer.Lifetime.Transient); b.Register<ServiceB>(VContainer.Lifetime.Transient); b.Register<ServiceA>(VContainer.Lifetime.Transient);
            Swap(b.Build());
        }
        public void BuildSingletonChain()
        {
            var b = new VContainer.ContainerBuilder();
            b.Register<ServiceD>(VContainer.Lifetime.Singleton); b.Register<ServiceC>(VContainer.Lifetime.Singleton); b.Register<ServiceB>(VContainer.Lifetime.Singleton); b.Register<ServiceA>(VContainer.Lifetime.Singleton);
            Swap(b.Build());
        }
        public object ResolveA() => _resolver.Resolve(typeof(ServiceA));
        public void BuildHundred()
        {
            var b = new VContainer.ContainerBuilder();
            b.Register<ServiceD>(VContainer.Lifetime.Transient);
            foreach (var t in ManyTypes.Hundred()) b.Register(t, VContainer.Lifetime.Transient);
            Install(b.Build());
        }
        public void ReleaseContainer() { _resolver?.Dispose(); _resolver = null; }
        // A Lifetime.Scoped registration in the root yields one instance per child scope
        // (ScopedContainer.ResolveCore -> CreateTrackedInstance).
        public bool SupportsParentScoped => true;
        public void PrepareParentScoped(bool withHundred)
        {
            var b = new VContainer.ContainerBuilder();
            b.Register<ScopedDep>(VContainer.Lifetime.Scoped);
            if (withHundred)
            {
                b.Register<ServiceD>(VContainer.Lifetime.Transient);
                foreach (var t in ManyTypes.Hundred()) b.Register(t, VContainer.Lifetime.Transient);
            }
            Swap(b.Build());
        }
        public ScopedDep ScopeParentRegistered()
        {
            using (var scope = _resolver.CreateScope()) return (ScopedDep)scope.Resolve(typeof(ScopedDep));
        }
        public bool ScopeParentSameWithin()
        {
            using (var scope = _resolver.CreateScope()) return ReferenceEquals(scope.Resolve(typeof(ScopedDep)), scope.Resolve(typeof(ScopedDep)));
        }
        public bool SupportsScopeRegistration => true;
        public void PrepareEmptyParent() => Swap(new VContainer.ContainerBuilder().Build());
        public ScopedDep ScopeOwnRegistration()
        {
            using (var scope = _resolver.CreateScope(b => b.Register<ScopedDep>(VContainer.Lifetime.Scoped)))
                return (ScopedDep)scope.Resolve(typeof(ScopedDep));
        }
        public bool ScopeOwnSameWithin()
        {
            using (var scope = _resolver.CreateScope(b => b.Register<ScopedDep>(VContainer.Lifetime.Scoped)))
                return ReferenceEquals(scope.Resolve(typeof(ScopedDep)), scope.Resolve(typeof(ScopedDep)));
        }
        private void Swap(VContainer.IObjectResolver r) { _resolver?.Dispose(); _resolver = r; }
        private void Install(VContainer.IObjectResolver r) { if (_resolver != null) throw new InvalidOperationException("ReleaseContainer() was not called before the build"); _resolver = r; }
        public void Dispose() { _resolver?.Dispose(); _resolver = null; }
    }

    public sealed class ReflexAdapter : IDiAdapter
    {
        public string Name => "Reflex";
        private Reflex.Core.Container _container;
        public object ResolveType(Type type) => _container.Resolve(type);
        public void BuildTransientChain()
        {
            var b = new Reflex.Core.ContainerBuilder();
            foreach (var t in new[] { typeof(ServiceD), typeof(ServiceC), typeof(ServiceB), typeof(ServiceA) })
                b.RegisterType(t, Reflex.Enums.Lifetime.Transient, Reflex.Enums.Resolution.Lazy);
            Swap(b.Build());
        }
        public void BuildSingletonChain()
        {
            var b = new Reflex.Core.ContainerBuilder();
            foreach (var t in new[] { typeof(ServiceD), typeof(ServiceC), typeof(ServiceB), typeof(ServiceA) })
                b.RegisterType(t, Reflex.Enums.Lifetime.Singleton, Reflex.Enums.Resolution.Lazy);
            Swap(b.Build());
        }
        public object ResolveA() => _container.Resolve<ServiceA>();
        public void BuildHundred()
        {
            var b = new Reflex.Core.ContainerBuilder();
            b.RegisterType(typeof(ServiceD), Reflex.Enums.Lifetime.Transient, Reflex.Enums.Resolution.Lazy);
            foreach (var t in ManyTypes.Hundred()) b.RegisterType(t, Reflex.Enums.Lifetime.Transient, Reflex.Enums.Resolution.Lazy);
            Install(b.Build());
        }
        public void ReleaseContainer() { Drop(_container); _container = null; }
        // ScopedTypeResolver keys its instances by the resolving container, so a Scoped
        // registration on the parent gives one instance per child scope.
        public bool SupportsParentScoped => true;
        public void PrepareParentScoped(bool withHundred)
        {
            var b = new Reflex.Core.ContainerBuilder();
            b.RegisterType(typeof(ScopedDep), Reflex.Enums.Lifetime.Scoped, Reflex.Enums.Resolution.Lazy);
            if (withHundred)
            {
                b.RegisterType(typeof(ServiceD), Reflex.Enums.Lifetime.Transient, Reflex.Enums.Resolution.Lazy);
                foreach (var t in ManyTypes.Hundred()) b.RegisterType(t, Reflex.Enums.Lifetime.Transient, Reflex.Enums.Resolution.Lazy);
            }
            Swap(b.Build());
        }
        public ScopedDep ScopeParentRegistered()
        {
            using (var scope = _container.Scope()) return scope.Resolve<ScopedDep>();
        }
        public bool ScopeParentSameWithin()
        {
            using (var scope = _container.Scope()) return ReferenceEquals(scope.Resolve<ScopedDep>(), scope.Resolve<ScopedDep>());
        }
        public bool SupportsScopeRegistration => true;
        public void PrepareEmptyParent() => Swap(new Reflex.Core.ContainerBuilder().Build());
        public ScopedDep ScopeOwnRegistration()
        {
            using (var scope = _container.Scope(b => b.RegisterType(typeof(ScopedDep), Reflex.Enums.Lifetime.Scoped, Reflex.Enums.Resolution.Lazy)))
                return scope.Resolve<ScopedDep>();
        }
        public bool ScopeOwnSameWithin()
        {
            using (var scope = _container.Scope(b => b.RegisterType(typeof(ScopedDep), Reflex.Enums.Lifetime.Scoped, Reflex.Enums.Resolution.Lazy)))
                return ReferenceEquals(scope.Resolve<ScopedDep>(), scope.Resolve<ScopedDep>());
        }
        private void Swap(Reflex.Core.Container c) { Drop(_container); _container = c; }
        private void Install(Reflex.Core.Container c) { if (_container != null) throw new InvalidOperationException("ReleaseContainer() was not called before the build"); _container = c; }

        // In the Editor, Reflex appends every root container to the static Container.RootContainers
        // list and Dispose() never removes it, so across samples the list grows, keeps disposed
        // containers alive and now and then resizes inside a timed build. Untimed, remove the
        // roots this benchmark created (and only those).
        private static readonly System.Collections.IList RootContainers =
            typeof(Reflex.Core.Container).GetField("RootContainers", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)?.GetValue(null) as System.Collections.IList;
        private static void Drop(Reflex.Core.Container c)
        {
            if (c == null) return;
            c.Dispose();
            RootContainers?.Remove(c);
        }
        public void Dispose() { Drop(_container); _container = null; }
    }

    public sealed class ZenjectAdapter : IDiAdapter
    {
        public string Name => "Zenject (Extenject)";
        private Zenject.DiContainer _container;
        public object ResolveType(Type type) => _container.Resolve(type);
        public void BuildTransientChain()
        {
            var c = new Zenject.DiContainer();
            c.Bind<ServiceD>().AsTransient(); c.Bind<ServiceC>().AsTransient(); c.Bind<ServiceB>().AsTransient(); c.Bind<ServiceA>().AsTransient();
            _container = c;
        }
        public void BuildSingletonChain()
        {
            var c = new Zenject.DiContainer();
            c.Bind<ServiceD>().AsSingle(); c.Bind<ServiceC>().AsSingle(); c.Bind<ServiceB>().AsSingle(); c.Bind<ServiceA>().AsSingle();
            _container = c;
        }
        public object ResolveA() => _container.Resolve<ServiceA>();
        public void BuildHundred()
        {
            var c = new Zenject.DiContainer();
            c.Bind<ServiceD>().AsTransient();
            // One statement binds every contract to itself, one transient provider each. Zenject
            // finalizes the last binding lazily; FlushBindings() keeps that work inside the timer
            // instead of leaving it to the untimed checksum.
            c.Bind(ManyTypes.Hundred()).AsTransient();
            c.FlushBindings();
            if (_container != null) throw new InvalidOperationException("ReleaseContainer() was not called before the build");
            _container = c;
        }
        // DiContainer has no Dispose: releasing it is dropping the reference, done untimed like the others.
        public void ReleaseContainer() { _container = null; }
        // Zenject has no scoped lifetime (ScopeTypes = Transient/Singleton): n/a in B1.
        public bool SupportsParentScoped => false;
        public void PrepareParentScoped(bool withHundred) => throw new NotSupportedException();
        public ScopedDep ScopeParentRegistered() => throw new NotSupportedException();
        public bool ScopeParentSameWithin() => throw new NotSupportedException();
        public bool SupportsScopeRegistration => true;
        public void PrepareEmptyParent() => _container = new Zenject.DiContainer();
        // A sub-container has no Dispose either, so there is nothing to dispose at the end of the op.
        public ScopedDep ScopeOwnRegistration()
        {
            var sub = _container.CreateSubContainer();
            sub.Bind<ScopedDep>().AsSingle();
            return sub.Resolve<ScopedDep>();
        }
        public bool ScopeOwnSameWithin()
        {
            var sub = _container.CreateSubContainer();
            sub.Bind<ScopedDep>().AsSingle();
            return ReferenceEquals(sub.Resolve<ScopedDep>(), sub.Resolve<ScopedDep>());
        }
        public void Dispose() { _container = null; }
    }
}
