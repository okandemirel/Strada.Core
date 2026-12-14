using System;

namespace Strada.Core.DI
{
    public enum Lifetime
    {
        Transient = 0,
        Singleton = 1,
        Scoped = 2
    }

    internal sealed class Registration
    {
        public Type ServiceType { get; }
        public Type ImplementationType { get; }
        public Lifetime Lifetime { get; }
        public Func<IContainer, object> Factory { get; }
        public object Instance { get; }
        /// <summary>
        /// True when the container runs <see cref="InjectionProcessor"/> over the instance after
        /// constructing it, so [Inject] fields, properties and methods are filled. Constructor
        /// injection alone leaves them null; ModuleBuilder.RegisterController/RegisterService
        /// opt in because the pattern base classes take their World, EventBus and container
        /// through an [Inject] method.
        /// </summary>
        public bool InjectMembers { get; }

        /// <summary>
        /// False for an instance the caller keeps ownership of: the container serves it but
        /// never disposes it. GameBootstrapper registers the bus, the World and the other
        /// framework objects this way, because it disposes them itself, after the container.
        /// </summary>
        public bool DisposeWithContainer { get; }

        // Cycle-detection mark, 0 = unvisited, 1 = visiting, 2 = visited. Set and reset within
        // one Build() (by the container's validation pass); a field read is what the
        // HashSet<Type> lookups it replaces cost per type.
        internal int VisitState;

        // The constructor this registration will be built through, looked up once per Build()
        // and shared by the three passes that need it: cycle detection, captive detection and
        // the factory build. Each of those used to ask the plan cache itself, and a
        // Type-keyed hash lookup costs about 180ns on Mono — more than the work it guards.
        internal Container.ConstructorPlan Plan;

        // Set on RegisterSelf's second key: the service key of the registration this one is
        // another name for. Such a registration builds nothing of its own; both keys share the
        // target's factory and singleton slot (M01-08).
        internal Type AliasOf;

        // The process-wide facts of ImplementationType, when the builder already looked them up
        // to validate the registration: the constructor plan is then reached through it, with
        // no second Type-keyed lookup in Build(). Null for instance, factory and alias registrations.
        internal TypeMeta ImplementationMeta;

        // TypeRegistry id of ServiceType, 0 when not yet known. The generic Register<T>
        // overloads read it from a static field for free; the Type-taking overloads pay the
        // dictionary lookup they would otherwise have paid inside Build().
        internal int TypeId;

        private Registration(Type serviceType, Type implementationType, Lifetime lifetime,
            Func<IContainer, object> factory, object instance, bool injectMembers = false, bool disposeWithContainer = true)
        {
            ServiceType = serviceType;
            ImplementationType = implementationType;
            Lifetime = lifetime;
            Factory = factory;
            Instance = instance;
            InjectMembers = injectMembers;
            DisposeWithContainer = disposeWithContainer;
        }

        public static Registration FromType(Type serviceType, Type implementationType, Lifetime lifetime, bool injectMembers = false)
        {
            return new Registration(serviceType, implementationType, lifetime, null, null, injectMembers);
        }

        public static Registration FromFactory(Type serviceType, Func<IContainer, object> factory, Lifetime lifetime)
        {
            return new Registration(serviceType, null, lifetime, factory, null);
        }

        public static Registration FromAlias(Type serviceType, Type targetServiceType)
        {
            return new Registration(serviceType, null, Lifetime.Transient, null, null) { AliasOf = targetServiceType };
        }

        public static Registration FromInstance(Type serviceType, object instance, bool disposeWithContainer = true)
        {
            return new Registration(serviceType, instance.GetType(), Lifetime.Singleton, null, instance,
                disposeWithContainer: disposeWithContainer);
        }
    }
}
