using System;
using System.Collections.Generic;
using System.Reflection;

namespace Strada.Core.DI
{
    public sealed class ContainerBuilder : IContainerBuilder
    {
        private readonly Dictionary<Type, Registration> _registrations = new();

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
        /// Builds the container and validates dependencies.
        /// </summary>
        /// <returns>The built IContainer.</returns>
        /// <exception cref="InvalidOperationException">Thrown if circular dependencies are detected.</exception>
        public IContainer Build()
        {
            // Serialised against another Build() on this builder. The cycle walk marks the
            // registration objects themselves and clears them afterwards; two builds running
            // at once read each other's marks and one of them reported a circular dependency
            // that does not exist. Building is a wiring step, not a hot path, so a lock is
            // the whole fix.
            lock (_buildLock)
            {
                DetectCircularDependencies();
                DetectCaptiveDependencies();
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
                    registration.Instance != null)
                    continue;

                var plan = registration.Plan ??= Container.ConstructorPlan.For(registration.ImplementationType);
                foreach (var param in plan.Parameters)
                {
                    if (_registrations.TryGetValue(param.ParameterType, out var depReg) &&
                        depReg.Lifetime == Lifetime.Scoped)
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
                    if (registration.Factory != null || registration.Instance != null)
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

                if (_registrations.TryGetValue(paramType, out var depReg) &&
                    depReg.Factory == null &&
                    depReg.Instance == null)
                {
                    DetectCycle(paramType, depReg);
                }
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
