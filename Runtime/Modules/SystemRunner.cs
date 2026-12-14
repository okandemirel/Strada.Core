using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Systems;
using Strada.Core.ECS.World;
using Strada.Core.Logging;
using Strada.Core.Sync;
using UnityEngine;

namespace Strada.Core.Modules
{
    /// <summary>
    /// Config-driven system runner that instantiates and executes ECS systems
    /// based on ModuleConfig definitions. Replaces direct SystemScheduler usage
    /// for modular system configuration.
    /// </summary>
    public sealed class SystemRunner : IDisposable, ISystemTimingSource
    {
        private readonly List<SystemInstance>[] _systemsByPhase;
        private readonly List<SystemInstance> _allSystems;
        private readonly EntityManager _entityManager;
        private readonly EventBus _eventBus;
        private readonly EntityHandleRegistry _handleRegistry;
        private readonly IContainer _container;
        private bool _initialized;
        private bool _disposed;

        // Non-zero while Initialize or a phase walks the phase lists. A system added then is
        // inserted when the walk ends: inserting ahead of the walk's index shifted the current
        // system under it, which updated (or initialized) it a second time. Allocated on first
        // use only, so a frame that adds nothing allocates nothing.
        private int _walking;
        private List<(SystemInstance Instance, int Phase)> _pendingInserts;

        // Names of the systems whose Initialize threw. Isolating the throw kept the other
        // systems running, but nothing told the bootstrap that the framework came up short;
        // it reported a full success with a system silently dead (DI-08).
        private readonly List<string> _initializationFailures = new List<string>();

        /// <summary>The systems whose Initialize threw; empty when every system came up.</summary>
        public IReadOnlyList<string> InitializationFailures => _initializationFailures;

        private readonly Dictionary<Type, double> _lastExecutionTimes = new Dictionary<Type, double>();
        private readonly Dictionary<Type, int> _lastExecutionFrames = new Dictionary<Type, int>();
        private int _lastExecutionFrame = -1;
        public IReadOnlyDictionary<Type, int> LastExecutionFrames => _lastExecutionFrames;

        /// <inheritdoc/>
        public IReadOnlyDictionary<Type, double> LastExecutionTimes => _lastExecutionTimes;

        /// <inheritdoc/>
        public int LastExecutionFrame => _lastExecutionFrame;

        /// <inheritdoc/>
        public void CollectSystems(List<(Type type, UpdatePhase phase)> output)
        {
            for (int phase = 0; phase < _systemsByPhase.Length; phase++)
            {
                var systems = _systemsByPhase[phase];
                for (int i = 0; i < systems.Count; i++)
                    output.Add((systems[i].System.GetType(), (UpdatePhase)phase));
            }
        }

        /// <summary>
        /// Wrapper that holds system instance along with its configuration.
        /// </summary>
        private struct SystemInstance
        {
            public readonly ISystem System;
            public readonly int Order;
            public readonly string Name;

            /// <summary>
            /// Set once this system has thrown. A system that faults every frame would otherwise
            /// write one stack trace per frame for the rest of the run, so only the first is logged.
            /// </summary>
            public bool Faulted;

            /// <summary>
            /// Set when Initialize threw. Such a system is never updated (it never came up), but it
            /// stays in the runner so teardown still disposes it.
            /// </summary>
            public bool InitFailed;

            /// <summary>
            /// Set for a system this runner created itself (the container did not build it), so
            /// its [Inject] members are filled when it initializes.
            /// </summary>
            public bool InjectMembers;

            public SystemInstance(ISystem system, int order, string name)
            {
                System = system;
                Order = order;
                Name = name;
                Faulted = false;
                InitFailed = false;
                InjectMembers = false;
            }
        }

        /// <summary>
        /// Creates a new SystemRunner.
        /// </summary>
        /// <param name="entityManager">The entity manager for system injection.</param>
        /// <param name="eventBus">The event bus for system injection.</param>
        /// <param name="handleRegistry">The entity handle registry for system injection.</param>
        /// <param name="container">The DI container for resolving system dependencies.</param>
        public SystemRunner(EntityManager entityManager, EventBus eventBus, EntityHandleRegistry handleRegistry, IContainer container = null)
        {
            _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
            _eventBus = eventBus;
            _handleRegistry = handleRegistry;
            _container = container;

            int phaseCount = Enum.GetValues(typeof(UpdatePhase)).Length;
            _systemsByPhase = new List<SystemInstance>[phaseCount];
            for (int i = 0; i < phaseCount; i++)
                _systemsByPhase[i] = new List<SystemInstance>(8);
            _allSystems = new List<SystemInstance>(32);
        }

        /// <summary>
        /// Gets the total number of registered systems.
        /// </summary>
        public int SystemCount => _allSystems.Count;

        /// <summary>
        /// Gets all registered systems.
        /// </summary>
        public IReadOnlyList<ISystem> GetAllSystems()
        {
            var result = new List<ISystem>(_allSystems.Count);
            foreach (var instance in _allSystems)
                result.Add(instance.System);
            return result;
        }

        /// <summary>
        /// Adds systems from a ModuleConfig to this runner.
        /// </summary>
        /// <param name="config">The module configuration containing system entries.</param>
        public void AddSystemsFromConfig(ModuleConfig config)
        {
            ThrowIfDisposed();

            if (config == null || !config.Enabled)
                return;

            // GetEnabledSystems() is the accessor that also filters out null list elements.
            // Walking config.Systems directly reproduced only the Enabled/IsValid predicates, so a
            // null entry — which OnValidate only strips in the Editor — dereferenced here.
            foreach (var entry in config.GetEnabledSystems())
            {
                var system = CreateSystem(entry, out bool createdHere);
                if (system != null)
                {
                    AddSystem(system, entry.Phase, entry.Order, entry.DisplayName, injectMembers: createdHere);
                }
            }
        }

        /// <summary>
        /// Adds systems from multiple ModuleConfigs, ordered by their priority.
        /// </summary>
        /// <param name="configs">The module configurations to process.</param>
        public void AddSystemsFromConfigs(IEnumerable<ModuleConfig> configs)
        {
            ThrowIfDisposed();

            if (configs == null)
                return;

            // A ModuleConfig listed twice would otherwise have every one of its systems
            // instantiated and ticked twice for the life of the process.
            var seen = new HashSet<ModuleConfig>();
            foreach (var config in configs)
            {
                if (config == null || !seen.Add(config))
                    continue;

                AddSystemsFromConfig(config);
            }
        }

        /// <summary>
        /// Adds a system instance directly.
        /// </summary>
        /// <param name="system">The system to add.</param>
        /// <param name="phase">The update phase for this system.</param>
        /// <param name="order">The execution order within the phase.</param>
        /// <param name="name">Optional display name for debugging.</param>
        public void AddSystem(ISystem system, UpdatePhase phase = UpdatePhase.Update, int order = 0, string name = null)
            => AddSystem(system, phase, order, name, injectMembers: false);

        private void AddSystem(ISystem system, UpdatePhase phase, int order, string name, bool injectMembers)
        {
            if (system == null) throw new ArgumentNullException(nameof(system));
            // Without this a system added after Dispose() is injected, initialized and inserted
            // into lists that will never be drained again — it can never be disposed, because the
            // _disposed short-circuit makes a second Dispose() a no-op.
            ThrowIfDisposed();

            bool initFailed = false;
            if (_initialized)
            {
                StradaLog.LogWarning("Adding system after initialization. System will be initialized immediately.", LogModule.Modules);
                InjectSystem(system);
                initFailed = !InitializeIsolated(system, name ?? system.GetType().Name, injectMembers);
            }

            // C# does not range-check enum casts and Unity deserializes enums as raw ints without
            // validating them, so a hand-edited asset or `AddSystem(sys, (UpdatePhase)99)` would
            // index past _systemsByPhase and abort the whole bootstrap.
            int phaseIndex = (int)phase;
            if ((uint)phaseIndex >= (uint)_systemsByPhase.Length)
            {
                StradaLog.LogError(
                    $"System '{name ?? system.GetType().Name}' has an out-of-range UpdatePhase ({phaseIndex}); defaulting to Update.",
                    LogModule.Modules);
                phaseIndex = (int)UpdatePhase.Update;
            }

            var instance = new SystemInstance(system, order, name ?? system.GetType().Name) { InitFailed = initFailed, InjectMembers = injectMembers };
            _allSystems.Add(instance);

            if (_walking > 0)
                (_pendingInserts ??= new List<(SystemInstance, int)>()).Add((instance, phaseIndex));
            else
                InsertIntoPhase(instance, phaseIndex);
        }

        private void InsertIntoPhase(SystemInstance instance, int phaseIndex)
        {
            var phaseList = _systemsByPhase[phaseIndex];

            int insertIndex = 0;
            for (int i = 0; i < phaseList.Count; i++)
            {
                if (phaseList[i].Order > instance.Order)
                    break;
                insertIndex++;
            }
            phaseList.Insert(insertIndex, instance);
        }

        private void EndWalk()
        {
            if (--_walking > 0 || _pendingInserts == null || _pendingInserts.Count == 0 || _disposed) return;
            // An insert can itself add nothing (insertion runs no system code), so one pass drains it.
            for (int i = 0; i < _pendingInserts.Count; i++)
                InsertIntoPhase(_pendingInserts[i].Instance, _pendingInserts[i].Phase);
            _pendingInserts.Clear();
        }

        /// <summary>
        /// Initializes all registered systems.
        /// </summary>
        public void Initialize()
        {
            ThrowIfDisposed();
            if (_initialized) return;
            _initialized = true;

            foreach (var instance in _allSystems)
            {
                InjectSystem(instance.System);
            }

            // A system added from another's Initialize is initialized by AddSystem and inserted
            // after this walk, so it is never initialized a second time by a later phase's pass.
            _walking++;
            try
            {
                var initSystems = _systemsByPhase[(int)UpdatePhase.Initialization];
                InitializePhase(initSystems);

                for (int phase = 1; phase < _systemsByPhase.Length; phase++)
                {
                    InitializePhase(_systemsByPhase[phase]);
                }
            }
            finally
            {
                EndWalk();
            }
        }

        private void InitializePhase(List<SystemInstance> systems)
        {
            for (int i = 0; i < systems.Count; i++)
            {
                if (InitializeIsolated(systems[i].System, systems[i].Name, systems[i].InjectMembers)) continue;
                var failed = systems[i];
                failed.InitFailed = true;
                systems[i] = failed;
            }
        }

        private bool InitializeIsolated(ISystem system, string name, bool injectMembers)
        {
            try
            {
                // A system this runner created has its [Inject] members filled first, as the
                // container fills those of a system it builds. Without it a ViewSyncSystem from a
                // module's Systems list ran every frame with no registry, and any documented
                // [Inject] system ran with its dependencies null (M04-05). An unregistered
                // dependency fails the system the way a throwing Initialize does.
                if (injectMembers && _container != null)
                    InjectionProcessor.Inject(system, _container);
                system.Initialize();
                return true;
            }
            catch (Exception ex)
            {
                // Without isolation, one system throwing in Initialize leaves every system
                // ordered after it uninitialized. The failure is recorded so the bootstrap can
                // report a degraded start instead of a full success.
                _initializationFailures.Add(name);
                StradaLog.LogError($"System '{name}' threw during Initialize.", LogModule.Modules);
                Debug.LogException(ex);
                return false;
            }
        }

        /// <summary>
        /// Updates systems in the Initialization phase. GameBootstrapper calls it once per frame
        /// ahead of <see cref="Update"/>, as World.Update does with SystemScheduler's.
        /// </summary>
        /// <remarks>
        /// Without it, a system in UpdatePhase.Initialization was injected and initialized, so
        /// the registration looked live, but never updated (M04-03).
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void InitializationUpdate(float deltaTime)
        {
            RunPhase((int)UpdatePhase.Initialization, deltaTime);
        }

        /// <summary>
        /// Updates systems in the Update phase.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Update(float deltaTime)
        {
            RunPhase((int)UpdatePhase.Update, deltaTime);
        }

        /// <summary>
        /// Updates systems in the LateUpdate phase.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void LateUpdate(float deltaTime)
        {
            RunPhase((int)UpdatePhase.LateUpdate, deltaTime);
        }

        /// <summary>
        /// Updates systems in the FixedUpdate phase.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void FixedUpdate(float fixedDeltaTime)
        {
            RunPhase((int)UpdatePhase.FixedUpdate, fixedDeltaTime);
        }

        /// <summary>
        /// Ticks every system in one phase, isolating each call so that a system which throws
        /// cannot stop the systems ordered after it. Without this, a single throwing system
        /// silently skipped every later system in its phase on every frame for the rest of the run.
        /// </summary>
        private void RunPhase(int phase, float deltaTime)
        {
            // A late frame can still arrive after teardown; degrade quietly rather than
            // touching cleared lists.
            if (_disposed) return;

            var systems = _systemsByPhase[phase];
            _walking++;
            try
            {
                for (int i = 0; i < systems.Count; i++)
                {
                    // Never came up: not updated, only disposed at teardown.
                    if (systems[i].InitFailed) continue;
                    try
                    {
#if UNITY_EDITOR
                        long start = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
                        systems[i].System.Update(deltaTime);
#if UNITY_EDITOR
                        // Same measurement the World's SystemScheduler takes, so the profiler and
                        // dashboard see the bootstrapper's systems too (EDX-03).
                        _lastExecutionTimes[systems[i].System.GetType()] =
                            (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                        _lastExecutionFrame = UnityEngine.Time.frameCount;
                        _lastExecutionFrames[systems[i].System.GetType()] = _lastExecutionFrame;
#endif
                    }
                    catch (Exception ex)
                    {
                        var instance = systems[i];
                        if (!instance.Faulted)
                        {
                            // Only the first throw is reported. A system that faults every frame would
                            // otherwise write one stack trace per frame for the rest of the run — the
                            // exception is still surfaced through Unity exactly as it was when it
                            // escaped to the MonoBehaviour boundary.
                            instance.Faulted = true;
                            systems[i] = instance;
                            StradaLog.LogError(
                                $"System '{instance.Name}' threw during Update; further exceptions from it are not reported.",
                                LogModule.Modules);
                            Debug.LogException(ex);
                        }
                    }
                }
            }
            finally
            {
                EndWalk();
            }
        }

        /// <summary>
        /// Disposes all systems in reverse order.
        /// </summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _lastExecutionTimes.Clear();

            // Every system is disposed here, a system the container built included: the
            // bootstrapper disposes this runner before the container, so its OnDispose can still
            // use what the container serves, and the container is told not to dispose it again.
            var owner = _container as Container;
            for (int i = _allSystems.Count - 1; i >= 0; i--)
            {
                bool released = owner != null && owner.ReleaseOwnership(_allSystems[i].System);
                try
                {
                    // Whoever disposes a container-built object runs its [DeConstruct] first.
                    if (released) LifecycleProcessor.InvokeDeConstruct(_allSystems[i].System);
                    _allSystems[i].System.Dispose();
                }
                catch (Exception ex)
                {
                    // Keep draining: one system throwing here previously skipped the disposal of
                    // every system registered before it and left the phase lists populated.
                    StradaLog.LogError($"System '{_allSystems[i].Name}' threw during Dispose.", LogModule.Modules);
                    Debug.LogException(ex);
                }
            }

            _allSystems.Clear();
            _pendingInserts?.Clear();
            for (int i = 0; i < _systemsByPhase.Length; i++)
                _systemsByPhase[i].Clear();
        }

        /// <summary>
        /// Gets debug information about registered systems.
        /// </summary>
        public string GetDebugInfo()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== SystemRunner Debug Info ===");
            sb.AppendLine($"Total Systems: {_allSystems.Count}");
            sb.AppendLine($"Initialized: {_initialized}");
            sb.AppendLine();

            string[] phaseNames = Enum.GetNames(typeof(UpdatePhase));
            for (int phase = 0; phase < _systemsByPhase.Length; phase++)
            {
                var systems = _systemsByPhase[phase];
                if (systems.Count == 0) continue;

                sb.AppendLine($"[{phaseNames[phase]}] ({systems.Count} systems):");
                for (int i = 0; i < systems.Count; i++)
                {
                    sb.AppendLine($"  {i + 1}. {systems[i].Name} (order: {systems[i].Order})");
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(SystemRunner));
        }

        private ISystem CreateSystem(SystemEntry entry, out bool createdHere)
        {
            createdHere = false;
            var systemType = entry.GetSystemType();
            if (systemType == null)
            {
                StradaLog.LogWarning($"System type is null for entry: {entry.DisplayName}", LogModule.Modules);
                return null;
            }

            if (_container != null && _container.IsRegistered(systemType))
            {
                return _container.Resolve(systemType) as ISystem;
            }

            if (!typeof(ISystem).IsAssignableFrom(systemType))
                throw new InvalidOperationException($"Type {systemType.Name} does not implement ISystem");

            createdHere = true;
            return Activator.CreateInstance(systemType) as ISystem;
        }

        private void InjectSystem(ISystem system)
        {
            if (system is SystemBase systemBase)
            {
                systemBase.Inject(_entityManager, _eventBus, _handleRegistry);
            }
        }
    }
}
