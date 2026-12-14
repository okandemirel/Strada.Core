using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Strada.Core.DI;
using Strada.Core.Logging;
using Strada.Core.Modules;
using Strada.Core.Core;
using Strada.Core.Communication;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.World;
using Strada.Core.Sync;
using Strada.Core.Services;
using Strada.Core.Utilities;

namespace Strada.Core.Bootstrap
{
    /// <summary>
    /// Where a <see cref="GameBootstrapper"/> is in its life. One boolean used to stand for
    /// all of this, and it could not tell a bootstrap that never started from one that was
    /// interrupted with a container and World already built (DI-07), nor a framework whose
    /// every system came up from one whose systems threw during Initialize (DI-08).
    /// </summary>
    public enum BootstrapState
    {
        /// <summary>Nothing has been acquired.</summary>
        NotStarted,
        /// <summary>Initialization is running; resources may already be acquired.</summary>
        Initializing,
        /// <summary>Every phase succeeded and every system initialized.</summary>
        Ready,
        /// <summary>The framework is running, but at least one system threw during Initialize.</summary>
        Degraded,
        /// <summary>A phase failed; everything acquired has been released.</summary>
        Failed,
        /// <summary>Shutdown ran; everything acquired has been released.</summary>
        ShutDown
    }

    /// <summary>
    /// Main entry point for initializing the Strada framework.
    /// Uses GameBootstrapperConfig with ModuleConfig ScriptableObjects.
    /// </summary>
    /// <remarks>
    /// FRAMEWORK DESIGN: GameBootstrapper exposes Container, Services, World, and Systems
    /// as mutable static properties. This is a deliberate single-World design — Strada
    /// currently supports exactly one bootstrapped World per process, and the static
    /// access points are the public entry to that World from non-DI call sites (eg.
    /// MonoBehaviours that did not go through the container). Multi-World support is
    /// future work and would replace these with container-scoped lookups; until then,
    /// the per-property "NOT thread-safe" remarks document the constraint.
    /// </remarks>
    [DefaultExecutionOrder(-1000)]
    public class GameBootstrapper : MonoBehaviour
    {
        private static GameBootstrapper _instance;

        [Header("Configuration")]
        [Tooltip("Game bootstrapper configuration")]
        [SerializeField] private GameBootstrapperConfig _gameConfig;

        // Deliberately NOT serialized. This is pure runtime state, and it is simultaneously the
        // guard for the per-frame update methods, for Shutdown(), and for the public Initialize().
        // Persisting it in the prefab/scene asset let a stray Inspector checkbox make all three
        // guards lie at once — a stale `true` tears down state that was never built.
        private bool _isInitialized;
        private bool _playerLoopInitialized;
        private BootstrapState _state = BootstrapState.NotStarted;

        /// <summary>Where this bootstrapper is in its life; see <see cref="BootstrapState"/>.</summary>
        public BootstrapState State => _state;

        /// <summary>
        /// Names of the systems whose Initialize threw during the last bootstrap. Non-empty
        /// exactly when <see cref="State"/> is <see cref="BootstrapState.Degraded"/>.
        /// </summary>
        public IReadOnlyList<string> InitializationFailures =>
            _systemRunner?.InitializationFailures ?? (IReadOnlyList<string>)Array.Empty<string>();

        /// <summary>The modules whose Initialize has completed, in initialization order.</summary>
        public IReadOnlyList<ModuleConfig> InitializedModules => _initializedModuleConfigs;

        private readonly List<ModuleConfig> _initializedModuleConfigs = new List<ModuleConfig>();
        private List<ModuleConfig> _sortedModules;
        private SystemRunner _systemRunner;
        private ECS.World.World _world;
        private EventBus _sharedEventBus;
        private EntityHandleRegistry _sharedHandleRegistry;
        private TimerService _timerService;
        private Patterns.PatternManager _patternManager;
        // Kept from Phase 3 to Phase 6 for the pattern registrations it recorded.
        private ModuleBuilder _moduleBuilder;
        // Phase 4 to 6: the components each module handed to the PatternManager itself during
        // its Initialize, with that module's position, and the module initializing now.
        private List<(int Module, object Component)> _handOffs;
        private int _initializingModule;

        private IContainer _container;
        private IServiceLocator _serviceLocator;
        private Exception _initializationError;

        /// <summary>
        /// Gets the global DI container instance.
        /// </summary>
        /// <remarks>
        /// <para>WARNING: This static reference is NOT thread-safe.</para>
        /// <para>The framework currently supports only a single World instance at a time.</para>
        /// <para>Do not access this property from background threads.</para>
        /// </remarks>
        public static IContainer Container { get; private set; }

        /// <summary>
        /// Gets the global service locator instance.
        /// </summary>
        /// <remarks>
        /// <para>WARNING: This static reference is NOT thread-safe.</para>
        /// <para>The framework currently supports only a single World instance at a time.</para>
        /// <para>Do not access this property from background threads.</para>
        /// </remarks>
        public static IServiceLocator Services { get; private set; }

        /// <summary>
        /// Gets the ECS World instance.
        /// </summary>
        /// <remarks>
        /// <para>WARNING: This static reference is NOT thread-safe.</para>
        /// <para>The framework currently supports only a single World instance at a time.</para>
        /// <para>Do not access this property from background threads.</para>
        /// <para>For multi-world support in the future, use container-scoped World resolution instead.</para>
        /// </remarks>
        public static ECS.World.World World { get; private set; }

        /// <summary>
        /// Gets the SystemRunner instance.
        /// </summary>
        /// <remarks>
        /// <para>WARNING: This static reference is NOT thread-safe.</para>
        /// <para>The framework currently supports only a single World instance at a time.</para>
        /// <para>Do not access this property from background threads.</para>
        /// </remarks>
        public static SystemRunner Systems { get; private set; }

        /// <summary>
        /// Gets whether the bootstrapper has completed initialization.
        /// </summary>
        public bool IsInitialized => _isInitialized;

        /// <summary>
        /// Event raised when initialization completes successfully.
        /// </summary>
        public event Action OnInitializationComplete;

        /// <summary>
        /// Event raised when initialization fails.
        /// </summary>
        public event Action<Exception> OnInitializationFailed;

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }
            _instance = this;

            if (_gameConfig == null)
            {
                StradaLog.LogError("No configuration assigned! Please assign a GameBootstrapperConfig.", LogModule.Bootstrap);
                return;
            }

            PlayerLoop.Initialize();
            _playerLoopInitialized = true;
            StartCoroutine(InitializeAsync());
        }

        private void Update()
        {
            if (!_isInitialized) return;
            // Initialization ahead of Update, as World.Update runs its scheduler (M04-03).
            _systemRunner?.InitializationUpdate(Time.deltaTime);
            _timerService?.Tick(Time.deltaTime);
            _systemRunner?.Update(Time.deltaTime);
        }

        private void LateUpdate()
        {
            if (!_isInitialized) return;
            _systemRunner?.LateUpdate(Time.deltaTime);
        }

        private void FixedUpdate()
        {
            if (!_isInitialized) return;
            _systemRunner?.FixedUpdate(Time.fixedDeltaTime);
        }

        private void OnDestroy()
        {
            Shutdown();

            if (_instance == this)
                _instance = null;
        }

        private IEnumerator InitializeAsync()
        {
            Log("=== Strada Framework Bootstrap Started ===");
            _state = BootstrapState.Initializing;

            Exception error = null;

            Log("Phase 1: Configuration Validation");
            if (_gameConfig.ValidateOnStart)
            {
                if (!_gameConfig.Validate(out var errors))
                {
                    var errorMessage = string.Join("\n", errors);
                    if (_gameConfig.FailOnValidationError)
                    {
                        HandleInitializationError(new InvalidOperationException($"Validation failed:\n{errorMessage}"));
                        yield break;
                    }
                    else
                    {
                        StradaLog.LogWarning($"Validation warnings:\n{errorMessage}", LogModule.Bootstrap);
                    }
                }
                else
                {
                    Log("Validation passed");
                }
            }

            // The World comes first: it needs only the bus, and the container registers it, its
            // EntityManager and the bus under IEventBus, which services and EntityMediators
            // resolve (M01-01).
            Log("Phase 2: Creating ECS World");
            if (!TryExecute(() => CreateWorld(), "World Creation", out error))
            {
                HandleInitializationError(error);
                yield break;
            }

            Log("Phase 3: Building Container");
            if (!TryExecute(() => BuildContainer(), "Container Building", out error))
            {
                HandleInitializationError(error);
                yield break;
            }

            Log("Phase 4: Module Initialization");
            yield return StartCoroutine(InitializeModulesAsync());

            if (_initializationError != null)
            {
                HandleInitializationError(_initializationError);
                yield break;
            }

            Log("Phase 5: System Initialization");
            if (!TryExecute(() => InitializeSystems(), "System Initialization", out error))
            {
                HandleInitializationError(error);
                yield break;
            }

            // Inside the error handling and before the success flag: a controller whose
            // OnInitialize throws is an initialization failure, not a ready framework.
            Log("Phase 6: Pattern Initialization");
            if (!TryExecute(() => { EnrolModulePatterns(); _patternManager.Initialize(); }, "Pattern Initialization", out error))
            {
                HandleInitializationError(error);
                yield break;
            }

            CompleteInitialization();
        }

        private void BuildContainer()
        {
            var builder = new ContainerBuilder();
            _moduleBuilder = new ModuleBuilder(builder);
            var moduleBuilder = _moduleBuilder;

            // The bootstrapper ticks it every frame (Update below); an Update call on it from
            // anywhere else is ignored rather than doubling every timer's speed (M01-04).
            _timerService = new TimerService { FrameworkOwned = true };
            // ONE PatternManager for the run, owned here and reachable from every module's
            // Initialize(IServiceLocator) so controllers and services registered by modules
            // get their Initialize, Tick and Dispose. Modules used to have nowhere to put
            // them: the generated ModuleConfig registered types in the container and nothing
            // ever ticked or initialized them (ED-03).
            _patternManager = new Patterns.PatternManager();

            // OWNERSHIP. This bootstrapper owns the bus, the handle registry, the timer service,
            // the PatternManager and the World (which owns its EntityManager; the bus was handed
            // to it, so it is not the World's). The container serves them but disposes only what
            // it constructs itself, so they are registered as borrowed; DisposeResourcesCore
            // disposes the container first and these after it, so a service's Dispose can still
            // publish, cancel a timer or touch an entity (M01-05).
            builder.RegisterBorrowedInstance(_sharedEventBus);
            builder.RegisterBorrowedInstance<IEventBus>(_sharedEventBus);
            builder.RegisterBorrowedInstance(_sharedHandleRegistry);
            builder.RegisterBorrowedInstance(_timerService);
            builder.RegisterBorrowedInstance(_patternManager);
            builder.RegisterBorrowedInstance(_world);
            builder.RegisterBorrowedInstance(_world.EntityManager);
            // A module that registers TimerService again made the container serve a second
            // one nobody ticks, so its timers never fired (M01-04); that registration is
            // ignored with a warning. The other keys stay overridable: a module may decorate
            // IEventBus, for one, and gets what it registers.
            moduleBuilder.ReserveFrameworkKeys(typeof(TimerService));
            // The same locator modules receive and GameBootstrapper.Services returns.
            builder.RegisterFactory<IServiceLocator>(c => new ServiceLocator(c), Lifetime.Singleton);

            // Topologically sort modules to ensure dependencies are initialized first
            _sortedModules = TopologicalSortModules(_gameConfig.GetEnabledModules().ToList());

            for (int i = 0; i < _sortedModules.Count; i++)
            {
                var module = _sortedModules[i];
                Log($"Installing module: {module.ModuleName}");
                moduleBuilder.CurrentModule = i;
                module.Install(moduleBuilder);
            }

            _container = builder.Build();
            _serviceLocator = _container.Resolve<IServiceLocator>();
            // One disposal owner per instance: the PatternManager disposes every controller and
            // service it holds, one the container built included, before the container, so their
            // OnDispose can still use what the container serves; the container then skips them.
            if (_container is Container owner)
                _patternManager.ReleaseOwnership = owner.ReleaseOwnership;
            // Published as soon as they exist, not after every phase: modules, systems and
            // controllers read them while they initialize, as ECS.md and TimerService.md show
            // (M01-02). A failed bootstrap clears them again in DisposeResourcesCore.
            Container = _container;
            Services = _serviceLocator;

            Log($"Container built with {_sortedModules.Count} modules");

            CreateSystemRunner();
        }

        /// <summary>
        /// Performs topological sort on modules based on their dependencies.
        /// Ensures dependencies are initialized before dependents.
        /// </summary>
        private List<ModuleConfig> TopologicalSortModules(List<ModuleConfig> modules)
        {
            var enabledSet = new HashSet<ModuleConfig>(modules);

            // Validate all dependencies are enabled
            foreach (var module in modules)
            {
                foreach (var dep in module.Dependencies)
                {
                    if (dep != null && !enabledSet.Contains(dep))
                    {
                        throw new InvalidOperationException(
                            $"Module '{module.ModuleName}' depends on '{dep.ModuleName}' which is not enabled. " +
                            "Enable the dependency or remove it from the dependency list.");
                    }
                }
            }

            // Sort by priority first, then topologically sort
            var orderedByPriority = modules.OrderBy(m => m.Priority);
            return TopologicalSorter<ModuleConfig>.Sort(
                orderedByPriority,
                m => m.Dependencies,
                m => m.ModuleName);
        }

        private void CreateWorld()
        {
            _sharedEventBus = new EventBus();
            _sharedHandleRegistry = new EntityHandleRegistry();
            _world = new ECSBuilder()
                .WithEventBus(_sharedEventBus)
                .Build();
            ECS.World.World.Current = _world;
            World = _world;
            // The registry is created without an EntityManager; without this every handle
            // stayed valid after its entity was destroyed (RT-06).
            _sharedHandleRegistry.AttachManager(_world.EntityManager);

            Log("World created");
        }

        private void CreateSystemRunner()
        {
            _systemRunner = new SystemRunner(_world.EntityManager, _world.EventBus, _sharedHandleRegistry, _container);
            // Use the same deduplicated, topologically sorted list that Install and Initialize use.
            // Re-querying GetEnabledModules() here returned the raw (undeduplicated) enumeration,
            // so a module listed twice had all of its systems instantiated and ticked twice while
            // Install/Initialize ran once.
            _systemRunner.AddSystemsFromConfigs(_sortedModules);
            Systems = _systemRunner;

            Log($"System runner created with {_systemRunner.SystemCount} systems");
        }

        /// <summary>
        /// Hands every controller and service a module registered through
        /// RegisterController/RegisterService to the PatternManager, which then initializes,
        /// ticks and disposes it. Runs after every module's Initialize: a generated module hands
        /// its own over there, and those are not registered twice. Initialization then follows
        /// module order, whichever way a component arrived: each module's hand-offs, then its
        /// recorded registrations, then the next module's (M01-03).
        /// </summary>
        private void EnrolModulePatterns()
        {
            var registrations = _moduleBuilder.PatternRegistrations;
            var handOffs = _handOffs ?? new List<(int, object)>();
            var order = new List<object>(registrations.Count + handOffs.Count);
            for (int module = 0; module < _sortedModules.Count; module++)
            {
                for (int i = 0; i < handOffs.Count; i++)
                {
                    if (handOffs[i].Module == module && IndexOfReference(order, handOffs[i].Component) < 0)
                        order.Add(handOffs[i].Component);
                }

                for (int i = 0; i < registrations.Count; i++)
                {
                    // Only registrations that survived: a key a later registration replaced was
                    // dropped from the list, so a scoped replacement is never resolved from the root.
                    var (key, isController, registeredBy) = registrations[i];
                    if (registeredBy != module) continue;
                    var component = _container.Resolve(key);
                    if (IndexOfReference(order, component) < 0) order.Add(component);
                    if (_patternManager.Contains(component)) continue;

                    if (isController)
                    {
                        if (component is Patterns.Interfaces.IController controller)
                            _patternManager.RegisterController(controller);
                    }
                    else if (component is Patterns.Interfaces.IService service)
                    {
                        _patternManager.RegisterService(service);
                    }
                }
            }
            _patternManager.OrderFirst(order);
            _moduleBuilder = null;
            _handOffs = null;
        }

        private static int IndexOfReference(List<object> list, object item)
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], item)) return i;
            return -1;
        }

        private IEnumerator InitializeModulesAsync()
        {
            _initializationError = null;

            // What each module hands to the PatternManager itself is initialized in that
            // module's turn, ahead of what a later module registered (EnrolModulePatterns).
            _handOffs = new List<(int, object)>();
            _patternManager.Registered = component => _handOffs?.Add((_initializingModule, component));

            // Use topologically sorted modules to ensure dependencies are initialized first
            for (int moduleIndex = 0; moduleIndex < _sortedModules.Count; moduleIndex++)
            {
                var module = _sortedModules[moduleIndex];
                _initializingModule = moduleIndex;
                try
                {
                    Log($"Initializing module: {module.ModuleName}");
                    module.Initialize(_serviceLocator);
                    _initializedModuleConfigs.Add(module);
                }
                catch (Exception ex)
                {
                    StradaLog.LogError($"Failed to initialize module {module.ModuleName}: {ex.Message}", LogModule.Bootstrap);
                    _initializationError = ex;
                    // The module may have acquired something before it threw — a player-loop
                    // callback, a subscription. It never reached the shutdown list, so its
                    // Shutdown was never called and those stayed behind. Contract: Shutdown
                    // must tolerate a partially completed Initialize.
                    try { module.Shutdown(); }
                    catch (Exception shutdownEx)
                    {
                        StradaLog.LogError($"Error shutting down module {module.ModuleName} after a failed Initialize: {shutdownEx.Message}", LogModule.Bootstrap);
                    }
                    yield break;
                }

                if (_gameConfig.AsyncInitialization)
                {
                    yield return null;
                }
            }

            // Later registrations (a system's Initialize) belong to no module's turn.
            _patternManager.Registered = null;
            Log($"Initialized {_initializedModuleConfigs.Count} modules");
        }

        private void InitializeSystems()
        {
            _world.Initialize();
            _systemRunner.Initialize();
            Log("Systems initialized");
        }

        private void CompleteInitialization()
        {
            _isInitialized = true;

            var failures = _systemRunner.InitializationFailures;
            if (failures.Count > 0)
            {
                // The framework runs, but not everything in it: say so rather than report the
                // same success a clean start reports.
                _state = BootstrapState.Degraded;
                StradaLog.LogWarning(
                    $"Bootstrap complete with {failures.Count} system(s) that failed to initialize: {string.Join(", ", failures)}",
                    LogModule.Bootstrap);
            }
            else
            {
                _state = BootstrapState.Ready;
            }

            Log("=== Strada Framework Bootstrap Complete ===");
            OnInitializationComplete?.Invoke();
        }

        private bool TryExecute(Action action, string phaseName, out Exception error)
        {
            error = null;
            try
            {
                action();
                return true;
            }
            catch (Exception ex)
            {
                error = ex;
                var detail = DescribeFailure($"{phaseName} failed", ex);
                Debug.LogError($"[GameBootstrapper] {detail}");
                StradaLog.LogError(detail, LogModule.Bootstrap);
                return false;
            }
        }

        private void HandleInitializationError(Exception ex)
        {
            var detail = DescribeFailure("Initialization failed", ex);
            Debug.LogError($"[GameBootstrapper] {detail}");
            DisposeResources();
            StradaLog.LogError(detail, LogModule.Bootstrap);
            _isInitialized = false;
            _state = BootstrapState.Failed;
            OnInitializationFailed?.Invoke(ex);
        }

        /// <summary>
        /// Builds the failure text once so that the release build cannot leak a stack trace.
        /// </summary>
        /// <remarks>
        /// StradaLog.LogError carries no [Conditional] attribute and is not compiled out in
        /// release, so appending ex.StackTrace to it undid the build gating on the adjacent
        /// Debug.LogError and shipped build-machine paths and internal type names to Player.log.
        /// </remarks>
        private static string DescribeFailure(string context, Exception ex)
        {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            return $"{context}: {ex}";
#else
            return $"{context}: {ex.Message}";
#endif
        }

        /// <summary>
        /// Removes the Strada player-loop systems this bootstrapper installed, if it installed any.
        /// </summary>
        /// <remarks>
        /// Awake() calls PlayerLoop.Initialize() before any initialization phase runs, but the
        /// matching Shutdown() used to sit behind the _isInitialized guard — which a failed or
        /// interrupted bootstrap never sets. The entries then stayed in Unity's global player loop
        /// for the rest of the process, and PlayerLoop's own _initialized flag made a later
        /// bootstrapper's Initialize() a silent no-op over the stale loop.
        /// </remarks>
        private void ReleasePlayerLoop()
        {
            if (!_playerLoopInitialized) return;
            _playerLoopInitialized = false;
            PlayerLoop.Shutdown();
        }

        private void Shutdown()
        {
            if (_tearingDown) return;

            switch (_state)
            {
                case BootstrapState.NotStarted:
                    // Nothing acquired but the player loop (duplicate instances bail out of
                    // Awake before even that, so this is a no-op for them).
                    ReleasePlayerLoop();
                    return;
                case BootstrapState.ShutDown:
                case BootstrapState.Failed:
                    // Already released, in HandleInitializationError or an earlier Shutdown.
                    ReleasePlayerLoop();
                    return;
            }

            // Initializing, Ready or Degraded: resources exist and are ours. A bootstrapper
            // destroyed mid-initialization used to take the "not initialized" exit above, so
            // its container, World and modules were never released (DI-07).
            Log("=== Strada Framework Shutdown Started ===");

            DisposeResources();
            _isInitialized = false;
            _state = BootstrapState.ShutDown;

            Log("=== Strada Framework Shutdown Complete ===");
        }

        // True while DisposeResources runs. The terminal state is assigned only afterwards,
        // so a module Shutdown (or a service Dispose) that destroyed this object re-entered
        // Shutdown through OnDestroy and started the whole teardown again from the top.
        private bool _tearingDown;

        private void DisposeResources()
        {
            if (_tearingDown) return;
            _tearingDown = true;
            try
            {
                DisposeResourcesCore();
            }
            finally
            {
                _tearingDown = false;
            }
        }

        private void DisposeResourcesCore()
        {
            for (int i = _initializedModuleConfigs.Count - 1; i >= 0; i--)
            {
                try
                {
                    var module = _initializedModuleConfigs[i];
                    Log($"Shutting down module: {module.ModuleName}");
                    module.Shutdown();
                }
                catch (Exception ex)
                {
                    StradaLog.LogError($"Error during module shutdown: {ex.Message}", LogModule.Bootstrap);
                }
            }
            _initializedModuleConfigs.Clear();

            // Teardown runs in the reverse of ownership: what uses a thing goes before it.
            // Controllers, services and systems are disposed here, by their runner, before the
            // container and the World they were built from (the container is told to skip the
            // ones it built), so an OnDispose that resolves or uses a cached singleton still
            // finds it alive.
            _patternManager?.Dispose();
            _patternManager = null;

            _systemRunner?.Dispose();
            _systemRunner = null;

            // The container disposes only the singletons it constructed (the framework objects
            // are registered as borrowed), and it goes before the timer service, the World and
            // the bus, so a singleton's Dispose can still use them (M01-05).
            if (_container is IDisposable disposable)
            {
                disposable.Dispose();
            }
            _container = null;
            _serviceLocator = null;
            _moduleBuilder = null;
            _handOffs = null;

            _timerService?.Dispose();
            _timerService = null;

            var world = _world;
            _world?.Dispose();
            _world = null;

            // Only clear the ambient World if it is still ours. World.Dispose already does exactly
            // this check; clearing unconditionally wiped a World that another bootstrapper owns.
            if (ReferenceEquals(ECS.World.World.Current, world))
            {
                ECS.World.World.Current = null;
            }

            // The bus is this bootstrapper's alone: the World was handed it and does not
            // dispose it (M02-04), and the container holds it as borrowed. Last, because
            // everything above may publish while it shuts down.
            _sharedEventBus?.Dispose();
            _sharedEventBus = null;
            _sharedHandleRegistry = null;

            // Otherwise this retains a reference to every ModuleConfig asset after teardown.
            _sortedModules = null;

            ReleasePlayerLoop();

            Container = null;
            Services = null;
            World = null;
            Systems = null;
        }

        private void Log(string message)
        {
            if (_gameConfig != null && _gameConfig.VerboseLogging)
            {
                StradaLog.LogDeep(message, LogModule.Bootstrap);
            }
        }

        /// <summary>
        /// Manually triggers initialization. Only use if auto-initialization is disabled.
        /// </summary>
        public void Initialize()
        {
            switch (_state)
            {
                case BootstrapState.Initializing:
                    StradaLog.LogWarning("Initialization is already running.", LogModule.Bootstrap);
                    return;
                case BootstrapState.Ready:
                case BootstrapState.Degraded:
                    StradaLog.LogWarning("Already initialized!", LogModule.Bootstrap);
                    return;
            }

            // NotStarted, Failed or ShutDown: everything from any earlier attempt has been
            // released, including the player loop, which has to come back first.
            if (!_playerLoopInitialized)
            {
                PlayerLoop.Initialize();
                _playerLoopInitialized = true;
            }

            StartCoroutine(InitializeAsync());
        }

        /// <summary>
        /// Gets the SystemRunner instance.
        /// </summary>
        public SystemRunner GetSystemRunner() => _systemRunner;

        /// <summary>
        /// Gets debug information about the current state.
        /// </summary>
        public string GetDebugInfo()
        {
            var sb = new System.Text.StringBuilder();
            sb.AppendLine("=== GameBootstrapper Debug Info ===");
            sb.AppendLine($"State: {_state}");
            sb.AppendLine($"Initialized: {_isInitialized}");
            if (InitializationFailures.Count > 0)
                sb.AppendLine($"Systems that failed to initialize: {string.Join(", ", InitializationFailures)}");

            if (_gameConfig != null)
            {
                sb.AppendLine($"Enabled Modules: {_gameConfig.EnabledModuleCount}");
            }

            if (_systemRunner != null)
            {
                sb.AppendLine();
                sb.Append(_systemRunner.GetDebugInfo());
            }

            return sb.ToString();
        }
    }
}
