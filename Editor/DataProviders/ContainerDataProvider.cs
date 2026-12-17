using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Strada.Core.Bootstrap;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.Editor.DataProviders.Models;
using UnityEngine;

namespace Strada.Core.Editor.DataProviders
{
    /// <summary>
    /// Provides access to DI container registration data for editor tools.
    /// Connects to Container at runtime via GameBootstrapper.Container.
    /// </summary>
    public class ContainerDataProvider : EditorDataProviderBase<ContainerSnapshot>, IContainerDataProvider
    {
        private static ContainerDataProvider _instance;
        private static readonly Dictionary<Type, Type[]> _constructorDependencyCache = new(64);

        /// <summary>
        /// Gets the singleton instance of the ContainerDataProvider.
        /// </summary>
        public static ContainerDataProvider Instance => _instance ??= new ContainerDataProvider();

        private ContainerDataProvider() { }

        /// <summary>
        /// Gets whether the container is available (Play Mode with initialized container).
        /// </summary>
        public override bool IsAvailable =>
            Application.isPlaying && GameBootstrapper.Container != null;

        /// <summary>
        /// Gets all service registrations from the container.
        /// </summary>
        public IReadOnlyList<ServiceRegistrationInfo> GetRegistrations()
        {
            var snapshot = GetData();
            return snapshot?.Registrations ?? (IReadOnlyList<ServiceRegistrationInfo>)Array.Empty<ServiceRegistrationInfo>();
        }

        /// <summary>
        /// Builds a dependency graph from the current registrations.
        /// </summary>
        public DependencyGraph BuildDependencyGraph()
        {
            var registrations = GetRegistrations();
            return BuildDependencyGraphFromRegistrations(registrations);
        }

        /// <summary>
        /// Checks if there is a circular dependency in the container.
        /// </summary>
        public bool HasCircularDependency(out List<Type> cycle)
        {
            cycle = null;
            var graph = BuildDependencyGraph();
            if (graph.HasCycle)
            {
                cycle = graph.CyclePath;
                return true;
            }
            return false;
        }

        protected override ContainerSnapshot FetchData()
        {
            var container = GameBootstrapper.Container;
            if (container == null)
                return null;

            var snapshot = new ContainerSnapshot
            {
                Timestamp = DateTime.Now,
                Registrations = ExtractRegistrations(container)
            };

            snapshot.RegistrationCount = snapshot.Registrations.Count;

            int singletonCount = 0;
            int transientCount = 0;
            int scopedCount = 0;
            for (int i = 0; i < snapshot.Registrations.Count; i++)
            {
                var reg = snapshot.Registrations[i];
                if (reg.Lifetime == Lifetime.Singleton) singletonCount++;
                else if (reg.Lifetime == Lifetime.Transient) transientCount++;
                else if (reg.Lifetime == Lifetime.Scoped) scopedCount++;
            }
            snapshot.SingletonCount = singletonCount;
            snapshot.TransientCount = transientCount;
            snapshot.ScopedCount = scopedCount;

            return snapshot;
        }

        internal List<ServiceRegistrationInfo> ExtractRegistrations(IContainer container)
        {
            var registrations = new List<ServiceRegistrationInfo>();

            if (container is not Container fastContainer)
                return registrations;

            try
            {
                var containerType = typeof(Container);
                var flags = BindingFlags.NonPublic | BindingFlags.Instance;

                var registeredTypesField = containerType.GetField("_registeredTypes", flags);
                var lifetimesField = containerType.GetField("_lifetimes", flags);
                var singletonsField = containerType.GetField("_singletons", flags);
                var registeredCountField = containerType.GetField("_registeredCount", flags);
                var implementationTypesField = containerType.GetField("_registeredImplementationTypes", flags);

                if (registeredTypesField == null || lifetimesField == null)
                {
                    Debug.LogWarning("[ContainerDataProvider] Could not access container internals via reflection");
                    return registrations;
                }

                var registeredTypes = (Type[])registeredTypesField.GetValue(fastContainer);
                var lifetimes = (Lifetime[])lifetimesField.GetValue(fastContainer);
                var singletons = (object[])singletonsField?.GetValue(fastContainer);
                var registeredCount = (int)registeredCountField.GetValue(fastContainer);
                // The implementation each service was registered with — known from build time,
                // instance or not. Reading it only off a live singleton left every other
                // interface binding with an empty dependency list (A-08).
                var implementationTypes = implementationTypesField?.GetValue(fastContainer) as Type[];

                for (int i = 0; i < registeredCount; i++)
                {
                    var serviceType = registeredTypes[i];
                    if (serviceType == null) continue;

                    var registration = new ServiceRegistrationInfo
                    {
                        ServiceType = serviceType,
                        ImplementationType = (implementationTypes != null && i < implementationTypes.Length ? implementationTypes[i] : null) ?? serviceType,
                        Lifetime = lifetimes[i],
                        HasInstance = singletons != null && singletons[i] != null
                    };

                    if (registration.HasInstance)
                    {
                        registration.ImplementationType = singletons[i].GetType();
                    }

                    // Dependencies come from the implementation's constructor. Asking the
                    // service type gave an empty list for every interface binding, so the
                    // graph showed those services as having no dependencies at all (A-08);
                    // for an interface without a live instance they are genuinely unknown.
                    // The container records no implementation type for an instance or factory
                    // registration: it never constructs those, so they resolve nothing (M07-42).
                    bool builtByContainer = implementationTypes == null ||
                                            (i < implementationTypes.Length && implementationTypes[i] != null);
                    registration.Dependencies = builtByContainer
                        ? GetConstructorDependencies(registration.ImplementationType)
                        : Array.Empty<Type>();

                    registrations.Add(registration);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[ContainerDataProvider] Error extracting registrations: {ex.Message}");
            }

            return registrations;
        }

        private Type[] GetConstructorDependencies(Type type)
        {
            if (_constructorDependencyCache.TryGetValue(type, out var cached))
                return cached;

            var result = DependenciesOf(type);
            _constructorDependencyCache[type] = result;
            return result;
        }

        /// <summary>
        /// The service types the container resolves to build <paramref name="type"/>: the
        /// parameters of the constructor it picks, then its [Inject] fields, properties and
        /// method parameters. Only the greediest constructor was read before, and [Inject]
        /// members not at all (M07-42, M10-80). A generated factory calls the same constructor.
        /// </summary>
        internal static Type[] DependenciesOf(Type type)
        {
            try
            {
                if (type == null || type.IsInterface || type.IsAbstract)
                    return Array.Empty<Type>();

                var result = new List<Type>();
                var constructor = PickConstructor(type);
                if (constructor != null)
                {
                    foreach (var parameter in constructor.GetParameters())
                        result.Add(parameter.ParameterType);
                }

                // Walked like InjectionProcessor: every declared level, any visibility, because
                // reflection does not return a base class's private members for a derived type.
                const BindingFlags declared = BindingFlags.Instance | BindingFlags.Public |
                                              BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
                for (var level = type; level != null && level != typeof(object); level = level.BaseType)
                {
                    foreach (var field in level.GetFields(declared))
                        if (field.IsDefined(typeof(InjectAttribute), true)) result.Add(field.FieldType);
                    foreach (var property in level.GetProperties(declared))
                        if (property.CanWrite && property.IsDefined(typeof(InjectAttribute), true)) result.Add(property.PropertyType);
                    foreach (var method in level.GetMethods(declared))
                    {
                        if (!method.IsDefined(typeof(InjectAttribute), true)) continue;
                        foreach (var parameter in method.GetParameters())
                            result.Add(parameter.ParameterType);
                    }
                }

                return result.Distinct().ToArray();
            }
            catch
            {
                return Array.Empty<Type>();
            }
        }

        /// <summary>
        /// The constructor Container.FindBestConstructor picks: the one with the most
        /// parameters among those whose every parameter the container can supply (no by-ref,
        /// pointer or value type), else the greediest.
        /// </summary>
        private static ConstructorInfo PickConstructor(Type type)
        {
            var constructors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            if (constructors.Length == 0) return null;
            if (constructors.Length == 1) return constructors[0];

            ConstructorInfo best = null, greediest = null;
            int bestCount = -1, greediestCount = -1;
            foreach (var constructor in constructors)
            {
                var parameters = constructor.GetParameters();
                if (parameters.Length > greediestCount)
                {
                    greediest = constructor;
                    greediestCount = parameters.Length;
                }

                if (parameters.Length <= bestCount) continue;
                bool suppliable = true;
                foreach (var parameter in parameters)
                {
                    var parameterType = parameter.ParameterType;
                    if (parameterType.IsByRef || parameterType.IsPointer || parameterType.IsValueType)
                    {
                        suppliable = false;
                        break;
                    }
                }
                if (suppliable)
                {
                    best = constructor;
                    bestCount = parameters.Length;
                }
            }
            return best ?? greediest;
        }

        private DependencyGraph BuildDependencyGraphFromRegistrations(IReadOnlyList<ServiceRegistrationInfo> registrations)
        {
            var graph = new DependencyGraph();
            var typeToNode = new Dictionary<Type, DependencyNode>();

            foreach (var reg in registrations)
            {
                var node = new DependencyNode
                {
                    ServiceType = reg.ServiceType,
                    ImplementationType = reg.ImplementationType,
                    Lifetime = reg.Lifetime
                };
                graph.Nodes.Add(node);
                typeToNode[reg.ServiceType] = node;
            }

            foreach (var reg in registrations)
            {
                foreach (var depType in reg.Dependencies)
                {
                    if (typeToNode.ContainsKey(depType))
                    {
                        graph.Edges.Add(new DependencyEdge
                        {
                            Source = reg.ServiceType,
                            Target = depType,
                            IsCircular = false
                        });
                    }
                }
            }

            graph.DetectCycles();

            return graph;
        }
    }

    /// <summary>
    /// Extended interface for container data provider with graph building capabilities.
    /// </summary>
    public interface IContainerDataProvider : IEditorDataProvider<ContainerSnapshot>
    {
        IReadOnlyList<ServiceRegistrationInfo> GetRegistrations();
        DependencyGraph BuildDependencyGraph();
        bool HasCircularDependency(out List<Type> cycle);
    }
}
