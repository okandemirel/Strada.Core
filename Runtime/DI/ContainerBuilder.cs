using System;
using System.Collections.Generic;
using System.Reflection;

namespace Strada.Core.DI
{
    public sealed class ContainerBuilder : IContainerBuilder
    {
        private readonly Dictionary<Type, Registration> _registrations = new();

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
            ValidateType(typeof(TImplementation));
            var registration = Registration.FromType(typeof(TInterface), typeof(TImplementation), lifetime);
            // Free here, a hash lookup inside Build(): TypeId<T> is a static field.
            registration.TypeId = TypeRegistry.GetId<TInterface>();
            _registrations[typeof(TInterface)] = registration;
            return this;
        }

        /// <summary>
        /// Registers a concrete type as itself.
        /// </summary>
        /// <typeparam name="T">The concrete type.</typeparam>
        /// <param name="lifetime">The lifetime of the service.</param>
        public ContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class
        {
            ValidateType(typeof(T));
            var registration = Registration.FromType(typeof(T), typeof(T), lifetime);
            registration.TypeId = TypeRegistry.GetId<T>();
            _registrations[typeof(T)] = registration;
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
            // One facts lookup covers both types in the common case where a concrete type is
            // registered as itself; a second hash of the same key is the sort of cost a
            // hundred-type build pays a hundred times.
            var implFacts = FactsOf(implementationType);
            if (!ReferenceEquals(serviceType, implementationType))
            {
                RejectOpenGeneric(serviceType);
                if (!serviceType.IsAssignableFrom(implementationType))
                    throw new ArgumentException($"'{implementationType.Name}' does not implement '{serviceType.Name}'");
            }
            if ((implFacts & TypeFact.Open) != 0) ThrowOpenGeneric(implementationType);
            if ((implFacts & TypeFact.AbstractOrInterface) != 0)
                throw new ArgumentException($"Cannot register abstract type or interface '{implementationType.Name}'");
            _registrations[serviceType] = Registration.FromType(serviceType, implementationType, lifetime);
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
            ValidateType(implementationType);
            _registrations[serviceType] = Registration.FromType(serviceType, implementationType, lifetime, injectMembers: true);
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
            _registrations[aliasKey] = Registration.FromAlias(aliasKey, targetKey);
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
            _registrations[typeof(T)] = registration;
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
            _registrations[typeof(T)] = registration;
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
            _registrations[typeof(T)] = registration;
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

            _registrations[serviceType] = Registration.FromInstance(serviceType, instance);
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
                if (ValidateOnBuild)
                {
                    DetectCircularDependencies();
                    DetectCaptiveDependencies();
                }
                return new Container(_registrations, autoRegisterSelf: true);
            }
        }

        private readonly object _buildLock = new object();

        /// <summary>
        /// Rejects Singleton -> Scoped constructor edges before they become a confusing runtime failure.
        /// </summary>
        /// <remarks>
        /// A singleton is built by the root container, which has no scope, so the scoped dependency
        /// resolves through the root's throwing factory and the caller sees "Cannot resolve scoped
        /// type from root container. Use CreateScope() first." on a type they resolved from a scope.
        /// The graph can never resolve, so failing at Build() with the real reason is strictly better.
        /// </remarks>
        private void DetectCaptiveDependencies()
        {
            // Nothing to catch without a scoped registration; skip the constructor walk.
            bool anyScoped = false;
            foreach (var kvp in _registrations) if (kvp.Value.Lifetime == Lifetime.Scoped) { anyScoped = true; break; }
            if (!anyScoped) return;

            foreach (var kvp in _registrations)
            {
                var registration = kvp.Value;

                if (registration.Lifetime != Lifetime.Singleton ||
                    registration.Factory != null ||
                    registration.Instance != null ||
                    registration.AliasOf != null)
                    continue;

                var plan = registration.Plan ??= Container.ConstructorPlan.For(registration.ImplementationType);
                foreach (var param in plan.Parameters)
                {
                    if (_registrations.TryGetValue(param.ParameterType, out var depReg) &&
                        Container.ResolveAlias(_registrations, depReg).Lifetime == Lifetime.Scoped)
                    {
                        throw new InvalidOperationException(
                            $"Captive dependency: Singleton '{kvp.Key.Name}' cannot depend on Scoped " +
                            $"'{param.ParameterType.Name}'. Register the dependent as Scoped, or the dependency as Singleton.");
                    }
                }
            }
        }

        // Type.IsAbstract / IsInterface / IsGenericTypeDefinition / ContainsGenericParameters
        // are reflection calls, each a few hundred nanoseconds on Mono; a hundred-type build
        // asked them four times per registration. Answered once per type, then cached.
        [Flags]
        private enum TypeFact : byte { None = 0, Open = 1, AbstractOrInterface = 2 }

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, TypeFact> TypeFacts =
            new System.Collections.Concurrent.ConcurrentDictionary<Type, TypeFact>();

        private static TypeFact FactsOf(Type type)
        {
            if (TypeFacts.TryGetValue(type, out var facts)) return facts;
            facts = TypeFact.None;
            // ContainsGenericParameters without an IsGenericType guard: an array of an open
            // generic (List<>[]) and a bare generic parameter are open too, and neither is
            // IsGenericType, so guarding on it let them through to a later, worse failure.
            if (type.IsGenericTypeDefinition || type.ContainsGenericParameters) facts |= TypeFact.Open;
            if (type.IsAbstract || type.IsInterface) facts |= TypeFact.AbstractOrInterface;
            TypeFacts.TryAdd(type, facts);
            return facts;
        }

        private static void ValidateType(Type type)
        {
            var facts = FactsOf(type);
            if ((facts & TypeFact.Open) != 0) ThrowOpenGeneric(type);
            if ((facts & TypeFact.AbstractOrInterface) != 0)
                throw new ArgumentException($"Cannot register abstract type or interface '{type.Name}'");
        }

        private static void ThrowOpenGeneric(Type type) =>
            throw new ArgumentException($"Cannot register open generic type '{type.Name}': register each closed type (e.g. IRepository<Player>) separately");

        // The container builds one factory per closed type; an open generic definition has
        // no factory and no type id, and used to fail later, inside Build, with a message
        // about something else.
        private static void RejectOpenGeneric(Type type)
        {
            if ((FactsOf(type) & TypeFact.Open) != 0) ThrowOpenGeneric(type);
        }

        private void DetectCircularDependencies()
        {
            // Marks live on the registrations themselves: the two HashSet<Type>s this used to
            // keep cost five hash operations per type, a third of a hundred-type build.
            try
            {
                foreach (var kvp in _registrations)
                {
                    var registration = kvp.Value;
                    if (registration.Factory != null || registration.Instance != null || registration.AliasOf != null)
                        continue;
                    if (registration.VisitState == 0)
                        DetectCycle(kvp.Key, registration);
                }
            }
            finally
            {
                foreach (var kvp in _registrations) kvp.Value.VisitState = 0;
            }
        }

        private void DetectCycle(Type serviceType, Registration registration)
        {
            if (registration.VisitState == 2)
                return;

            if (registration.VisitState == 1)
                throw new InvalidOperationException($"Circular dependency detected involving type '{serviceType.Name}'");

            registration.VisitState = 1;

            var plan = registration.Plan ??= Container.ConstructorPlan.For(registration.ImplementationType);
            var parameters = plan.Parameters;

            foreach (var param in parameters)
            {
                var paramType = param.ParameterType;

                // The one build-time "not registered" check, for every type registration
                // whichever factory will build it: a generated factory used to skip it, so its
                // type built cleanly and failed at the first resolve (M01-07). IContainer is
                // the container's own self registration, added when it is constructed.
                if (!_registrations.TryGetValue(paramType, out var depReg))
                {
                    if (paramType == typeof(IContainer)) continue;
                    throw Container.MissingDependency(paramType, registration.ImplementationType);
                }

                depReg = Container.ResolveAlias(_registrations, depReg);
                if (depReg.Factory == null && depReg.Instance == null)
                    DetectCycle(depReg.ServiceType, depReg);
            }

            registration.VisitState = 2;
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
