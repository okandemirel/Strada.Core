using System;
using System.Collections.Generic;
using System.Linq;
using Strada.Core.Core;
using Strada.Core.Patterns.Interfaces;

namespace Strada.Core.Patterns
{
    /// <summary>
    /// Orchestrates the Patterns architecture.
    /// Manages the lifecycle, ticking, and updates of Controllers and Services.
    /// </summary>
    public sealed class PatternManager : IDisposable, ILoopRunner
    {
        private readonly List<IController> _controllers = new();
        private readonly List<IService> _services = new();
        private readonly List<IFixedTickController> _fixedControllers = new();
        private readonly List<ITickable> _tickables = new();
        private readonly List<IFixedTickable> _fixedTickables = new();
        private readonly List<ILateTickable> _lateTickables = new();
        private bool _disposed;
        private bool _registeredWithLoop;

        // Initializing is distinct from Initialized: a component registered while Initialize
        // runs joins the walk (services before controllers), one registered after it has
        // finished is initialized by its Register call (M04-06).
        private enum State { NotInitialized, Initializing, Initialized }
        private State _state;

        // Of _services, the entries Initialize has already initialized are [0, _servicesDone);
        // the walk initializes the rest in IOrderedService order before every controller.
        private int _servicesDone;

        /// <summary>True once <see cref="Initialize"/> has run.</summary>
        public bool IsInitialized => _state == State.Initialized;

        /// <summary>
        /// Takes a component's disposal over from whatever else would dispose it (the DI
        /// container that constructed it). <see cref="Dispose"/> calls it for each component it
        /// disposes, so the component is disposed once, here, while that container and the
        /// dependencies it serves are still alive.
        /// </summary>
        internal Func<object, bool> ReleaseOwnership;

        /// <summary>Told of every component registered, as it is registered.</summary>
        internal Action<object> Registered;

        /// <summary>
        /// Gets the number of registered controllers.
        /// </summary>
        public int ControllerCount => _controllers.Count;

        /// <summary>
        /// Gets the number of registered services.
        /// </summary>
        public int ServiceCount => _services.Count;

        /// <summary>
        /// Registers a controller and adds it to relevant update loops.
        /// </summary>
        /// <remarks>
        /// Registered after <see cref="Initialize"/> has finished, it is initialized here and
        /// joins the update loops only once that succeeded; if it throws, it is not registered.
        /// </remarks>
        public void RegisterController(IController controller)
        {
            if (controller == null) throw new ArgumentNullException(nameof(controller));
            if (_disposed) throw new ObjectDisposedException(nameof(PatternManager));
            // By reference: two distinct instances that compare equal (a record) are two components.
            if (IndexOfReference(_controllers, controller) >= 0)
                throw new InvalidOperationException(
                    $"Controller '{controller.GetType().Name}' is already registered.");

            _controllers.Add(controller);
            Registered?.Invoke(controller);
            if (_state == State.Initialized)
            {
                try { controller.Initialize(); }
                catch
                {
                    _controllers.RemoveAt(IndexOfReference(_controllers, controller));
                    throw;
                }
            }
            PublishController(controller);
        }

        private void PublishController(IController controller)
        {
            var alreadyFixedTicked = false;
            if (controller is IFixedTickController fixedController)
            {
                _fixedControllers.Add(fixedController);
                alreadyFixedTicked = true;
            }

            // IFixedTickController.FixedTick(float) and IFixedTickable.FixedTick(float) are the
            // same signature, so one C# method satisfies both interfaces. Registering the
            // controller in both lists made OnFixedUpdate invoke it twice per physics step.
            RegisterTickables(controller, alreadyFixedTicked);
        }

        /// <summary>
        /// Registers a service and adds it to relevant update loops.
        /// </summary>
        /// <remarks>As <see cref="RegisterController"/> for a registration after initialization.</remarks>
        public void RegisterService(IService service)
        {
            if (service == null) throw new ArgumentNullException(nameof(service));
            if (_disposed) throw new ObjectDisposedException(nameof(PatternManager));
            if (IndexOfReference(_services, service) >= 0)
                throw new InvalidOperationException(
                    $"Service '{service.GetType().Name}' is already registered.");

            _services.Add(service);
            Registered?.Invoke(service);
            if (_state == State.Initialized)
            {
                try { service.Initialize(); }
                catch
                {
                    _services.RemoveAt(IndexOfReference(_services, service));
                    _servicesDone = _services.Count;
                    throw;
                }
                _servicesDone = _services.Count;
            }
            RegisterTickables(service);
        }

        /// <summary>True when <paramref name="component"/> itself (by reference) is registered.</summary>
        internal bool Contains(object component) =>
            (component is IController controller && IndexOfReference(_controllers, controller) >= 0) ||
            (component is IService service && IndexOfReference(_services, service) >= 0);

        /// <summary>
        /// Before <see cref="Initialize"/>: moves the given components, in the given order, ahead
        /// of every other one, so initialization follows module order however each component was
        /// handed over (a generated module hands its own over during its Initialize, earlier than
        /// the bootstrapper enrols a preceding hand-written module's registrations).
        /// </summary>
        internal void OrderFirst(IReadOnlyList<object> order)
        {
            if (_state != State.NotInitialized) return;
            Reorder(_services, order);
            Reorder(_controllers, order);
        }

        private static void Reorder<T>(List<T> list, IReadOnlyList<object> order) where T : class
        {
            var reordered = new List<T>(list.Count);
            for (int i = 0; i < order.Count; i++)
            {
                if (order[i] is T item && IndexOfReference(list, item) >= 0 && IndexOfReference(reordered, item) < 0)
                    reordered.Add(item);
            }
            for (int i = 0; i < list.Count; i++)
            {
                if (IndexOfReference(reordered, list[i]) < 0)
                    reordered.Add(list[i]);
            }
            list.Clear();
            list.AddRange(reordered);
        }

        private static int IndexOfReference<T>(List<T> list, T item) where T : class
        {
            for (int i = 0; i < list.Count; i++)
                if (ReferenceEquals(list[i], item)) return i;
            return -1;
        }

        private void RegisterTickables(object component, bool skipFixedTickable = false)
        {
            if (component is ITickable tickable)
                _tickables.Add(tickable);

            if (!skipFixedTickable && component is IFixedTickable fixedTickable)
                _fixedTickables.Add(fixedTickable);

            if (component is ILateTickable lateTickable)
                _lateTickables.Add(lateTickable);
        }

        /// <summary>
        /// Initializes all registered services and controllers.
        /// Services are initialized first, ordered by priority.
        /// </summary>
        /// <remarks>
        /// Every service is initialized before every controller, including components registered
        /// while this runs: a service registered from a controller's Initialize goes before the
        /// next controller, a controller registered from a service's waits for the controllers.
        /// Each component is initialized once. Enumerating the live lists threw "Collection was
        /// modified" for a controller and silently skipped a service (M04-06).
        /// </remarks>
        public void Initialize()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(PatternManager));
            // Once. The bootstrapper owns one manager for the whole run, and every module's
            // Initialize registers into it; a second Initialize would re-run every component's
            // Initialize (Base guards its own, a plain IController does not).
            if (_state != State.NotInitialized) return;
            _state = State.Initializing;

            InitializePendingServices();
            for (int i = 0; i < _controllers.Count; i++)
            {
                _controllers[i].Initialize();
                InitializePendingServices();
            }

            _state = State.Initialized;
            RegisterWithPlayerLoop();
        }

        // Initializes the services registered since the last call, each batch in
        // IOrderedService order (stable on registration order), until none is pending.
        private void InitializePendingServices()
        {
            while (_servicesDone < _services.Count)
            {
                int from = _servicesDone;
                int to = _services.Count;
                var batch = _services.GetRange(from, to - from)
                    .OrderBy(s => s is IOrderedService ordered ? ordered.InitializationOrder : int.MaxValue)
                    .ToArray();
                _servicesDone = to;
                foreach (var service in batch)
                    service.Initialize();
            }
        }

        /// <summary>
        /// Registers update callbacks with the PlayerLoop.
        /// </summary>
        public void RegisterWithPlayerLoop()
        {
            if (_registeredWithLoop) return;
            _registeredWithLoop = true;

            PlayerLoop.RegisterUpdate(OnUpdate);
            PlayerLoop.RegisterLateUpdate(OnLateUpdate);
            PlayerLoop.RegisterFixedUpdate(OnFixedUpdate);
        }

        /// <summary>
        /// Unregisters update callbacks from the PlayerLoop.
        /// </summary>
        public void UnregisterFromPlayerLoop()
        {
            if (!_registeredWithLoop) return;
            _registeredWithLoop = false;

            PlayerLoop.UnregisterUpdate(OnUpdate);
            PlayerLoop.UnregisterLateUpdate(OnLateUpdate);
            PlayerLoop.UnregisterFixedUpdate(OnFixedUpdate);
        }

        public void Update(float deltaTime) => OnUpdate(deltaTime);
        public void FixedUpdate(float fixedDeltaTime) => OnFixedUpdate(fixedDeltaTime);
        public void LateUpdate(float deltaTime) => OnLateUpdate(deltaTime);

        public void OnUpdate(float deltaTime)
        {
            for (int i = 0; i < _tickables.Count; i++)
            {
                var tickable = _tickables[i];
                try { tickable.Tick(deltaTime); }
                catch (Exception ex) { LogComponentException(tickable, "Tick", ex); }
            }
        }

        public void OnFixedUpdate(float fixedDeltaTime)
        {
            for (int i = 0; i < _fixedControllers.Count; i++)
            {
                var controller = _fixedControllers[i];
                try { controller.FixedTick(fixedDeltaTime); }
                catch (Exception ex) { LogComponentException(controller, "FixedTick", ex); }
            }

            for (int i = 0; i < _fixedTickables.Count; i++)
            {
                var fixedTickable = _fixedTickables[i];
                try { fixedTickable.FixedTick(fixedDeltaTime); }
                catch (Exception ex) { LogComponentException(fixedTickable, "FixedTick", ex); }
            }
        }

        public void OnLateUpdate(float deltaTime)
        {
            for (int i = 0; i < _lateTickables.Count; i++)
            {
                var lateTickable = _lateTickables[i];
                try { lateTickable.LateTick(deltaTime); }
                catch (Exception ex) { LogComponentException(lateTickable, "LateTick", ex); }
            }
        }

        /// <summary>
        /// Reports a failure from a registered component.
        /// </summary>
        /// <remarks>
        /// The message names the offending type — with dozens of registered tickables the old
        /// text identified none of them. The exception goes through Debug.LogException rather
        /// than being interpolated into the message: Exception.ToString() drags the full stack
        /// trace (and, in a Mono build with symbols, absolute source paths) into release player
        /// logs, and allocates a multi-KB string every frame when a component throws every frame.
        /// </remarks>
        private static void LogComponentException(object component, string phase, Exception ex)
        {
            var typeName = component != null ? component.GetType().Name : "<null>";
            UnityEngine.Debug.LogError($"Exception in {typeName}.{phase}: {ex.Message}");
            UnityEngine.Debug.LogException(ex);
        }

        /// <summary>
        /// Retrieves a registered service of the specified type.
        /// </summary>
        public T GetService<T>() where T : class, IService
        {
            return _services.OfType<T>().FirstOrDefault();
        }

        /// <summary>
        /// Retrieves a registered controller of the specified type.
        /// </summary>
        public T GetController<T>() where T : class, IController
        {
            return _controllers.OfType<T>().FirstOrDefault();
        }

        /// <summary>
        /// Disposes the manager and all registered components.
        /// </summary>
        public void Dispose()
        {
            if (_disposed)
                return;

            _disposed = true;

            UnregisterFromPlayerLoop();

            // The tick loops already isolate every callback; teardown needs the same treatment.
            // A single throwing controller used to abort the remaining controllers, skip the
            // entire service loop and skip the list clears below — and because _disposed is set
            // first, Dispose could never be retried, so the whole registered component graph
            // leaked on one failure.
            try
            {
                for (int i = _controllers.Count - 1; i >= 0; i--)
                    DisposeComponent(_controllers[i]);

                for (int i = _services.Count - 1; i >= 0; i--)
                    DisposeComponent(_services[i]);
                ReleaseOwnership = null;
            }
            finally
            {
                _controllers.Clear();
                _services.Clear();
                _fixedControllers.Clear();
                _tickables.Clear();
                _fixedTickables.Clear();
                _lateTickables.Clear();
            }
        }

        private void DisposeComponent(object component)
        {
            if (!(component is IDisposable disposable)) return;
            // One disposal owner: the container that constructed it no longer disposes it, so
            // its [DeConstruct] methods are run here, before Dispose, as the container would.
            bool released = ReleaseOwnership?.Invoke(component) == true;

            try
            {
                if (released) Strada.Core.DI.LifecycleProcessor.InvokeDeConstruct(component);
                disposable.Dispose();
            }
            catch (Exception ex) { LogComponentException(component, "Dispose", ex); }
        }
    }
}
