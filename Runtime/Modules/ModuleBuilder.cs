using System;
using System.Collections.Generic;
using Strada.Core.DI;

namespace Strada.Core.Modules
{
    /// <summary>
    /// Implementation of IModuleBuilder that wraps the DI ContainerBuilder.
    /// Provides a fluent, VContainer-like API for module configuration.
    /// </summary>
    public sealed class ModuleBuilder : IModuleBuilder
    {
        // ContainerBuilder exposes Register<T>(Lifetime) and Register<TInterface,TImplementation>(Lifetime).
        // Both have the identical parameter signature (Lifetime), so the arity-agnostic
        // GetMethod(name, Type[]) overload matches both and throws AmbiguousMatchException.
        // The generic-arity-aware overload is the only one that can tell them apart.
        private static readonly System.Reflection.MethodInfo SelfRegisterMethod =
            typeof(ContainerBuilder).GetMethod(nameof(ContainerBuilder.Register), 1, new[] { typeof(Lifetime) })
            ?? throw new InvalidOperationException(
                "ContainerBuilder.Register<T>(Lifetime) not found — Strada.Core is built against an incompatible ContainerBuilder.");

        private static readonly System.Reflection.MethodInfo PairRegisterMethod =
            typeof(ContainerBuilder).GetMethod(nameof(ContainerBuilder.Register), 2, new[] { typeof(Lifetime) })
            ?? throw new InvalidOperationException(
                "ContainerBuilder.Register<TInterface,TImplementation>(Lifetime) not found — Strada.Core is built against an incompatible ContainerBuilder.");

        private readonly ContainerBuilder _containerBuilder;

        /// <summary>
        /// Creates a new ModuleBuilder wrapping the given ContainerBuilder.
        /// </summary>
        /// <param name="containerBuilder">The underlying container builder.</param>
        public ModuleBuilder(ContainerBuilder containerBuilder)
        {
            _containerBuilder = containerBuilder ?? throw new ArgumentNullException(nameof(containerBuilder));
        }

        /// <inheritdoc/>
        public IModuleBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton)
            where TInterface : class
            where TImplementation : class, TInterface
        {
            _containerBuilder.Register<TInterface, TImplementation>(lifetime);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class
        {
            _containerBuilder.Register<T>(lifetime);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder Register(Type interfaceType, Type implementationType, Lifetime lifetime = Lifetime.Singleton)
        {
            if (interfaceType == null || implementationType == null)
            {
                throw new ArgumentNullException(interfaceType == null ? nameof(interfaceType) : nameof(implementationType));
            }

            if (interfaceType == implementationType)
            {
                var genericMethod = SelfRegisterMethod.MakeGenericMethod(implementationType);
                genericMethod.Invoke(_containerBuilder, new object[] { lifetime });
            }
            else
            {
                var genericMethod = PairRegisterMethod.MakeGenericMethod(interfaceType, implementationType);
                genericMethod.Invoke(_containerBuilder, new object[] { lifetime });
            }

            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder RegisterInstance<T>(T instance) where T : class
        {
            _containerBuilder.RegisterInstance(instance);
            return this;
        }

        // Service types registered through the runtime-typed overload, so a second module
        // asset of the same ModuleConfig type is refused instead of replacing the first.
        private HashSet<Type> _runtimeTypedInstances;

        /// <inheritdoc/>
        public IModuleBuilder RegisterInstance(Type serviceType, object instance)
        {
            if (serviceType == null) throw new ArgumentNullException(nameof(serviceType));
            _runtimeTypedInstances ??= new HashSet<Type>();
            if (!_runtimeTypedInstances.Add(serviceType))
                throw new InvalidOperationException(
                    $"'{serviceType.Name}' is already registered as an instance. Two module assets of the same " +
                    "ModuleConfig type cannot both be installed; give each its own type, or install one.");
            _containerBuilder.RegisterInstance(serviceType, instance);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder RegisterFactory<T>(Func<IServiceLocator, T> factory, Lifetime lifetime = Lifetime.Singleton)
            where T : class
        {
            // The container hands the factory whichever resolver is resolving it — the root
            // container, or the ContainerScope a scoped service is being created in. This used
            // to cache the first locator "because the container never changes"; the container
            // does not, but the scope does, so every later scope's factory resolved its
            // dependencies from the FIRST scope, two scopes shared one set of scoped services,
            // and once that first scope was disposed every new scope failed with
            // ObjectDisposedException. One small wrapper per resolve is the price of a factory
            // that sees its own scope (DI-01).
            _containerBuilder.RegisterFactory<T>(container =>
                factory(new ServiceLocator(container)), lifetime);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder RegisterModel<TInterface, TImplementation>()
            where TInterface : class
            where TImplementation : class, TInterface
        {
            return Register<TInterface, TImplementation>(Lifetime.Singleton);
        }

        // Controllers and services are the framework's pattern classes: their base type takes
        // the container, World and EventBus through an [Inject] method, and a generated
        // controller declares its service as an [Inject] field. A plain Register<T>() only ran
        // the constructor, so a module's controller resolved with every one of those null and
        // the generated lifecycle bodies never received anything (ED-03). These registrations
        // ask the container to run member injection after construction.

        /// <inheritdoc/>
        public IModuleBuilder RegisterController<T>() where T : class
        {
            _containerBuilder.RegisterWithMemberInjection(typeof(T), typeof(T), Lifetime.Singleton);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder RegisterService<TInterface, TImplementation>()
            where TInterface : class
            where TImplementation : class, TInterface
        {
            _containerBuilder.RegisterWithMemberInjection(typeof(TInterface), typeof(TImplementation), Lifetime.Singleton);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder RegisterService<T>() where T : class
        {
            _containerBuilder.RegisterWithMemberInjection(typeof(T), typeof(T), Lifetime.Singleton);
            return this;
        }

        /// <inheritdoc/>
        public IModuleBuilder RegisterFactory<TInterface, TImplementation>()
            where TInterface : class
            where TImplementation : class, TInterface
        {
            return Register<TInterface, TImplementation>(Lifetime.Singleton);
        }
    }
}
