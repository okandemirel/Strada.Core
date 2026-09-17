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
        /// <summary>Builds a container with 100 transient types (each depending on ServiceD).</summary>
        void BuildHundred();
        /// <summary>Creates a child scope holding a scoped ScopedDep, resolves it, disposes the scope.</summary>
        int ScopeResolveDispose();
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
        public int ScopeResolveDispose() => new ScopedDep().Value;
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
        public void BuildHundred()
        {
            var b = new Strada.Core.DI.ContainerBuilder();
            b.Register<ServiceD>(Strada.Core.DI.Lifetime.Transient);
            foreach (var t in ManyTypes.Hundred()) b.Register(t, t, Strada.Core.DI.Lifetime.Transient);
            Swap(b.Build());
        }
        public int ScopeResolveDispose()
        {
            using (var scope = _container.CreateScope()) return scope.Resolve<ScopedDep>().Value;
        }
        public void PrepareScoped()
        {
            var b = new Strada.Core.DI.ContainerBuilder();
            b.Register<ScopedDep>(Strada.Core.DI.Lifetime.Scoped);
            Swap(b.Build());
        }
        private void Swap(IContainer c) { _container?.Dispose(); _container = c; }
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
            Swap(b.Build());
        }
        public int ScopeResolveDispose()
        {
            using (var scope = _resolver.CreateScope(b => b.Register<ScopedDep>(VContainer.Lifetime.Scoped)))
                return ((ScopedDep)scope.Resolve(typeof(ScopedDep))).Value;
        }
        public void PrepareScoped()
        {
            var b = new VContainer.ContainerBuilder();
            Swap(b.Build());
        }
        private void Swap(VContainer.IObjectResolver r) { _resolver?.Dispose(); _resolver = r; }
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
            Swap(b.Build());
        }
        public int ScopeResolveDispose()
        {
            using (var scope = _container.Scope(b => b.RegisterType(typeof(ScopedDep), Reflex.Enums.Lifetime.Scoped, Reflex.Enums.Resolution.Lazy)))
                return scope.Resolve<ScopedDep>().Value;
        }
        public void PrepareScoped() => Swap(new Reflex.Core.ContainerBuilder().Build());
        private void Swap(Reflex.Core.Container c) { _container?.Dispose(); _container = c; }
        public void Dispose() { _container?.Dispose(); _container = null; }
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
            foreach (var t in ManyTypes.Hundred()) c.Bind(t).AsTransient();
            _container = c;
        }
        public int ScopeResolveDispose()
        {
            var sub = _container.CreateSubContainer();
            sub.Bind<ScopedDep>().AsSingle();
            return sub.Resolve<ScopedDep>().Value;
        }
        public void PrepareScoped() => _container = new Zenject.DiContainer();
        public void Dispose() { _container = null; }
    }
}
