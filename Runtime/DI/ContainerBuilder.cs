using System;
using System.Collections.Generic;
using System.Reflection;

namespace Strada.Core.DI
{
    public sealed class ContainerBuilder : IContainerBuilder
    {
        // In registration order; a later registration of a type replaces an earlier one when
        // the container indexes them by type id (Container's constructor), in the earlier
        // one's position. A Type-keyed dictionary did that here, at a hash and compare through
        // the default Type comparer per registration, plus its rehashes as it grew: more than
        // everything else a hundred-type registration pass did.
        private readonly List<Registration> _registrations = new();

        private void Add(Registration registration)
        {
            // Every overload knows the id already (a static field, or the one TypeMeta lookup
            // its checks make), except the rare ones that register by an unchecked Type.
            if (registration.TypeId == 0) registration.TypeId = TypeRegistry.GetId(registration.ServiceType);
            _registrations.Add(registration);
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD || STRADA_VALIDATE
        private const bool ValidateOnBuildDefault = true;
#else
        private const bool ValidateOnBuildDefault = false;
#endif

        /// <summary>
        /// Whether <see cref="Build"/> validates the whole graph: every constructor parameter is
        /// registered, there is no constructor cycle, and no singleton depends on a scoped
        /// service. True in the Editor and in Development builds; false in a release build
        /// unless the scripting define <c>STRADA_VALIDATE</c> is set. With it off a broken graph
        /// still fails, at the first resolve that reaches the broken part, except that a
        /// constructor cycle then overflows the stack. See Documentation~/Decisions.md.
        /// </summary>
        public bool ValidateOnBuild { get; set; } = ValidateOnBuildDefault;

        /// <summary>
        /// Registers a service with an interface and implementation type.
        /// </summary>
        /// <typeparam name="TInterface">The interface type.</typeparam>
        /// <typeparam name="TImplementation">The implementation type.</typeparam>
        /// <param name="lifetime">The lifetime of the service (Singleton or Transient).</param>
        public ContainerBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton)
            where TInterface : class
            where TImplementation : class, TInterface
        {
            var meta = ValidateType(typeof(TImplementation));
            var registration = Registration.FromType(typeof(TInterface), typeof(TImplementation), lifetime);
            registration.ImplementationMeta = meta;
            // Free here, a hash lookup inside Build(): TypeId<T> is a static field.
            registration.TypeId = TypeRegistry.GetId<TInterface>();
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers a concrete type as itself.
        /// </summary>
        /// <typeparam name="T">The concrete type.</typeparam>
        /// <param name="lifetime">The lifetime of the service.</param>
        public ContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class
        {
            var meta = ValidateType(typeof(T));
            var registration = Registration.FromType(typeof(T), typeof(T), lifetime);
            registration.ImplementationMeta = meta;
            registration.TypeId = TypeRegistry.GetId<T>();
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers a service by runtime types, for callers that build a container from a
        /// list of types (a module composed at runtime, a benchmark, a plug-in host). The
        /// same validation as the generic overloads.
        /// </summary>
        public ContainerBuilder Register(Type serviceType, Type implementationType, Lifetime lifetime = Lifetime.Singleton)
        {
            if (serviceType == null) throw new ArgumentNullException(nameof(serviceType));
            if (implementationType == null) throw new ArgumentNullException(nameof(implementationType));
            // One lookup covers both types in the common case where a concrete type is
            // registered as itself, and it also yields the type id and, from the second build
            // on, the constructor plan: a hash of the same key per question is the sort of
            // cost a hundred-type build pays a hundred times.
            var implMeta = TypeRegistry.MetaOf(implementationType);
            var serviceMeta = implMeta;
            if (!ReferenceEquals(serviceType, implementationType))
            {
                serviceMeta = TypeRegistry.MetaOf(serviceType);
                if (serviceMeta.IsOpen) ThrowOpenGeneric(serviceType);
                if (!serviceType.IsAssignableFrom(implementationType))
                    throw new ArgumentException($"'{implementationType.Name}' does not implement '{serviceType.Name}'");
            }
            if (implMeta.IsOpen) ThrowOpenGeneric(implementationType);
            if (implMeta.IsAbstractOrInterface)
                throw new ArgumentException($"Cannot register abstract type or interface '{implementationType.Name}'");
            // A value type has no type id below int.MaxValue, so Build() sized its index table
            // from that and overflowed (M10-56). Refused here, as RegisterInstance refuses one.
            if (serviceMeta.IsValueType)
                throw new ArgumentException($"Cannot register value type '{serviceType.Name}' as a service");
            var registration = Registration.FromType(serviceType, implementationType, lifetime);
            registration.ImplementationMeta = implMeta;
            registration.TypeId = serviceMeta.RegistryId;
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers a type whose [Inject] members the container fills after construction.
        /// </summary>
        /// <remarks>
        /// Kept as a type registration (not a factory) on purpose: the implementation type stays
        /// known, so constructor-cycle and captive-dependency checks and the generated-factory
        /// lookup all still apply. A factory wrapper would have hidden it from all three.
        /// </remarks>
        internal ContainerBuilder RegisterWithMemberInjection(Type serviceType, Type implementationType, Lifetime lifetime)
        {
            if (serviceType == null) throw new ArgumentNullException(nameof(serviceType));
            if (implementationType == null) throw new ArgumentNullException(nameof(implementationType));
            if (!serviceType.IsAssignableFrom(implementationType))
                throw new ArgumentException($"'{implementationType.Name}' does not implement '{serviceType.Name}'");
            var meta = ValidateType(implementationType);
            var registration = Registration.FromType(serviceType, implementationType, lifetime, injectMembers: true);
            registration.ImplementationMeta = meta;
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers <paramref name="aliasKey"/> as another name for the registration under
        /// <paramref name="targetKey"/>: both keys resolve the same instance, which is built
        /// and disposed once. Used for RegisterSelf, with the concrete type as the target, so a
        /// later registration of that key still yields an object of the alias's type.
        /// </summary>
        /// <summary>
        /// Registers <typeparamref name="TAlias"/> as another name for the registration under
        /// <typeparamref name="TTarget"/>: both keys resolve the same instance, which is built
        /// and disposed once. Register <typeparamref name="TTarget"/> itself as well. This is
        /// how an [AutoRegister(As = ..., RegisterSelf = true)] type is registered: registering
        /// the type under both keys made two singletons of it.
        /// </summary>
        public ContainerBuilder RegisterAlias<TAlias, TTarget>()
            where TAlias : class
            where TTarget : class, TAlias
            => RegisterAlias(typeof(TAlias), typeof(TTarget));

        internal ContainerBuilder RegisterAlias(Type aliasKey, Type targetKey)
        {
            if (aliasKey == null) throw new ArgumentNullException(nameof(aliasKey));
            if (targetKey == null) throw new ArgumentNullException(nameof(targetKey));
            if (!aliasKey.IsAssignableFrom(targetKey))
                throw new ArgumentException($"'{targetKey.Name}' is not a '{aliasKey.Name}'");
            if (aliasKey == targetKey) return this;
            Add(Registration.FromAlias(aliasKey, targetKey));
            return this;
        }

        /// <summary>
        /// Registers a service using a factory delegate.
        /// </summary>
        /// <typeparam name="T">The service type.</typeparam>
        /// <param name="factory">The factory function.</param>
        /// <param name="lifetime">The lifetime of the service.</param>
        public ContainerBuilder RegisterFactory<T>(Func<IContainer, T> factory, Lifetime lifetime = Lifetime.Transient)
            where T : class
        {
            if (factory == null)
                throw new ArgumentNullException(nameof(factory));

            var registration = Registration.FromFactory(typeof(T), container => factory(container), lifetime);
            registration.TypeId = TypeRegistry.GetId<T>();
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers an existing instance as a singleton.
        /// </summary>
        /// <typeparam name="T">The service type.</typeparam>
        /// <param name="instance">The instance to register.</param>
        public ContainerBuilder RegisterInstance<T>(T instance) where T : class
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            var registration = Registration.FromInstance(typeof(T), instance);
            registration.TypeId = TypeRegistry.GetId<T>();
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers an existing instance that the caller keeps ownership of: the container
        /// resolves it but never disposes it. For objects whose owner disposes them on its own
        /// schedule, and objects reachable under several keys, which RegisterInstance would
        /// push onto the disposal stack once per key.
        /// </summary>
        internal ContainerBuilder RegisterBorrowedInstance<T>(T instance) where T : class
        {
            if (instance == null)
                throw new ArgumentNullException(nameof(instance));

            var registration = Registration.FromInstance(typeof(T), instance, disposeWithContainer: false);
            registration.TypeId = TypeRegistry.GetId<T>();
            Add(registration);
            return this;
        }

        /// <summary>
        /// Registers an existing instance under a service type known only at runtime.
        /// </summary>
        /// <remarks>
        /// ModuleConfig.Install called RegisterInstance(this) from the base class, so T was
        /// inferred as ModuleConfig for every module: no module was resolvable by its own type,
        /// and the ModuleConfig key held whichever asset installed last (DI-02).
        /// </remarks>
        public ContainerBuilder RegisterInstance(Type serviceType, object instance)
        {
            if (serviceType == null) throw new ArgumentNullException(nameof(serviceType));
            if (instance == null) throw new ArgumentNullException(nameof(instance));
            RejectOpenGeneric(serviceType);
            if (serviceType.IsValueType)
                throw new ArgumentException($"Cannot register value type '{serviceType.Name}' as a service");
            if (!serviceType.IsInstanceOfType(instance))
                throw new ArgumentException($"Instance of '{instance.GetType().Name}' is not a '{serviceType.Name}'");

            Add(Registration.FromInstance(serviceType, instance));
            return this;
        }

        /// <summary>
        /// Builds the container, validating the graph first when <see cref="ValidateOnBuild"/> is set.
        /// </summary>
        /// <returns>The built IContainer.</returns>
        /// <exception cref="InvalidOperationException">Thrown, when validating, for an unregistered
        /// constructor parameter, a circular dependency or a captive dependency.</exception>
        public IContainer Build()
        {
            // Serialised against another Build() on this builder. The cycle walk marks the
            // registration objects themselves and clears them afterwards; two builds running
            // at once read each other's marks and one of them reported a circular dependency
            // that does not exist. Building is a wiring step, not a hot path, so a lock is
            // the whole fix.
            lock (_buildLock)
            {
                // The validation (constructor cycles, unregistered constructor parameters,
                // captive dependencies) runs inside the container's construction, before any
                // factory is made, over the index tables the container builds anyway: walking
                // the builder's Type-keyed dictionary hashed every dependency's Type again.
                return new Container(_registrations, autoRegisterSelf: true, validate: ValidateOnBuild);
            }
        }

        private readonly object _buildLock = new object();

        // Type.IsAbstract / IsInterface / IsGenericTypeDefinition / ContainsGenericParameters
        // are reflection calls, each a few hundred nanoseconds on Mono; a hundred-type build
        // asked them four times per registration. Answered once per type (TypeMeta), then
        // cached with the type's id and constructor plan.
        private static TypeMeta ValidateType(Type type)
        {
            var meta = TypeRegistry.MetaOf(type);
            if (meta.IsOpen) ThrowOpenGeneric(type);
            if (meta.IsAbstractOrInterface)
                throw new ArgumentException($"Cannot register abstract type or interface '{type.Name}'");
            return meta;
        }

        private static void ThrowOpenGeneric(Type type) =>
            throw new ArgumentException($"Cannot register open generic type '{type.Name}': register each closed type (e.g. IRepository<Player>) separately");

        // The container builds one factory per closed type; an open generic definition has
        // no factory and no type id, and used to fail later, inside Build, with a message
        // about something else.
        private static void RejectOpenGeneric(Type type)
        {
            if (TypeRegistry.MetaOf(type).IsOpen) ThrowOpenGeneric(type);
        }

        IContainerBuilder IContainerBuilder.Register<TInterface, TImplementation>(Lifetime lifetime)
        {
            return Register<TInterface, TImplementation>(lifetime);
        }

        IContainerBuilder IContainerBuilder.Register<T>(Lifetime lifetime)
        {
            return Register<T>(lifetime);
        }

        IContainerBuilder IContainerBuilder.RegisterFactory<T>(Func<IContainer, T> factory, Lifetime lifetime)
        {
            return RegisterFactory(factory, lifetime);
        }

        IContainerBuilder IContainerBuilder.RegisterInstance<T>(T instance)
        {
            return RegisterInstance(instance);
        }

        IContainerBuilder IContainerBuilder.RegisterInstance(Type serviceType, object instance)
        {
            return RegisterInstance(serviceType, instance);
        }
    }
}
