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

        private Registration(Type serviceType, Type implementationType, Lifetime lifetime,
            Func<IContainer, object> factory, object instance, bool injectMembers = false)
        {
            ServiceType = serviceType;
            ImplementationType = implementationType;
            Lifetime = lifetime;
            Factory = factory;
            Instance = instance;
            InjectMembers = injectMembers;
        }

        public static Registration FromType(Type serviceType, Type implementationType, Lifetime lifetime, bool injectMembers = false)
        {
            return new Registration(serviceType, implementationType, lifetime, null, null, injectMembers);
        }

        public static Registration FromFactory(Type serviceType, Func<IContainer, object> factory, Lifetime lifetime)
        {
            return new Registration(serviceType, null, lifetime, factory, null);
        }

        public static Registration FromInstance(Type serviceType, object instance)
        {
            return new Registration(serviceType, instance.GetType(), Lifetime.Singleton, null, instance);
        }
    }
}
