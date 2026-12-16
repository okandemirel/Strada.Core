using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using Strada.Core.Logging;

namespace Strada.Core.DI
{
    /// <summary>
    /// High-performance dependency injection container with support for Singleton, Transient, and Scoped lifetimes.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Container instances should be created using <see cref="ContainerBuilder"/> and typically live for the
    /// duration of the application. The container is thread-safe for resolution operations.
    /// </para>
    /// <para>
    /// Singleton resolution uses lock-free patterns with Interlocked.CompareExchange for optimal performance.
    /// Scoped services require creating a scope via <see cref="CreateScope"/>.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// var builder = new ContainerBuilder();
    /// builder.Register&lt;IMyService, MyService&gt;(Lifetime.Singleton);
    /// using var container = builder.Build();
    /// var service = container.Resolve&lt;IMyService&gt;();
    /// </code>
    /// </example>
    public sealed class Container : IContainer, IIndexResolver
    {
        // Everything this container disposes: IDisposable instances, and instances with a
        // [DeConstruct] method, which need not be IDisposable (see DisposeOwned).
        private readonly Stack<object> _disposalStack = new Stack<object>();
        private readonly object _lock = new object();
        private readonly Func<IIndexResolver, object>[] _factories;
        private readonly Func<IIndexResolver, object>[] _scopedFactories;
        private readonly object[] _singletons;
        private readonly Lifetime[] _lifetimes;
        private readonly int[] _typeIdToIndex;
        private readonly int _maxTypeId;
        private readonly Type[] _registeredTypes;
        /// <summary>Per registration, the type whose generated factory was consulted (null for instance and factory registrations).</summary>
        private readonly Type[] _registeredImplementationTypes;
        private int _registeredCount;
        private volatile bool _disposed;

        // Scopes handed out by CreateScope and not yet disposed, oldest first. Each occupies a
        // tracking slot: a REUSABLE weak reference (so a scope the caller forgets stays
        // collectable, with its instances) linked by index into a live list. A scope knows its
        // slot, so its Dispose unlinks it in O(1) and returns the slot, weak reference and all,
        // to a free list. Slots whose scope was collected undisposed are reclaimed by a sweep
        // that runs only when the free list is empty, before the arrays grow. Warmed, creating
        // and disposing a scope allocates no bookkeeping at all; a List of a new WeakReference
        // per scope, removed in O(live scopes), did (M01-12). All of it guarded by _lock.
        private WeakReference<ContainerScope>[] _slotRefs = Array.Empty<WeakReference<ContainerScope>>();
        private int[] _slotPrev = Array.Empty<int>(), _slotNext = Array.Empty<int>();
        private int _liveHead = -1, _liveTail = -1, _freeHead = -1;

        // Registration index -> dense slot among the Scoped registrations (-1 otherwise), so a
        // scope's instance array is sized by the scoped registrations alone. Derived from
        // _lifetimes on the first CreateScope rather than in the build.
        private int[] _scopedSlots;
        private int _scopedCount;

        // Factory delegates currently executing on this thread. A factory delegate is opaque to
        // ContainerBuilder's build-time cycle detection, so a cycle between two factory
        // registrations would otherwise recurse until the stack is exhausted — and
        // StackOverflowException cannot be caught, it kills the process with no Unity log entry.
        [ThreadStatic] private static List<object> t_activeFactories;

        /// <param name="registrations">In registration order. A later registration of a type replaces an
        /// earlier one in that one's position (as a dictionary keyed by the type would).</param>
        internal Container(List<Registration> registrations, bool autoRegisterSelf = false, bool validate = false)
        {
            // Type id -> index. It is also what makes the last registration of a key win: the
            // builder keeps a plain list (a Type-keyed dictionary there hashed every key of every
            // build), and this table, which the container needs anyway, dedups it.
            int selfId = TypeId<IContainer>.Id;
            int maxId = autoRegisterSelf ? selfId : 0;
            for (int i = 0; i < registrations.Count; i++)
                if (registrations[i].TypeId > maxId) maxId = registrations[i].TypeId;
            var map = new int[maxId + 1];
            for (int i = 0; i < map.Length; i++) map[i] = -1;
            int count = 0;
            for (int i = 0; i < registrations.Count; i++)
            {
                ref int slot = ref map[registrations[i].TypeId];
                if (slot < 0) slot = count++;
            }

            // The container's own registration under IContainer, unless the caller registered
            // that key. It is never added to the caller's list: a builder may be built twice,
            // and the second container must not inherit the first one's self registration. It
            // takes the last index.
            Registration self = null;
            if (autoRegisterSelf && map[selfId] < 0)
            {
                self = Registration.FromInstance(typeof(IContainer), this);
                self.TypeId = selfId;
                map[selfId] = count++;
            }

            _typeIdToIndex = map;
            _maxTypeId = maxId;
            _registeredCount = count;
            _registeredTypes = new Type[count];
            _registeredImplementationTypes = new Type[count];
            _factories = new Func<IIndexResolver, object>[count];
            _scopedFactories = new Func<IIndexResolver, object>[count];
            _singletons = new object[count];
            _lifetimes = new Lifetime[count];

            // The registrations in index order. Every later pass (validation, aliases,
            // factories) finds a dependency's registration by its type id through
            // _typeIdToIndex and this array, never by hashing its Type again.
            var byIndex = new Registration[count];
            for (int i = 0; i < registrations.Count; i++)
            {
                var registration = registrations[i];
                int index = map[registration.TypeId];
                byIndex[index] = registration;
                _registeredTypes[index] = registration.ServiceType;
            }
            if (self != null)
            {
                byIndex[count - 1] = self;
                _registeredTypes[count - 1] = typeof(IContainer);
            }

            if (validate)
            {
                // ContainerBuilder.ValidateOnBuild. Runs before anything is wired, so a graph
                // that fails leaves nothing behind: no factory exists and no instance has been
                // taken onto the disposal stack.
                // The container's own IContainer registration is not one the caller made:
                // validation follows an alias as far as the caller's registrations go, as it did
                // when the builder validated them before the container existed.
                int implicitSelf = self != null ? count - 1 : -1;
                DetectCircularDependencies(byIndex, implicitSelf);
                DetectCaptiveDependencies(byIndex, implicitSelf);
            }
            MapAliases(byIndex);
            BuildFactories(byIndex);
        }

        /// <summary>
        /// Resolves an instance of the specified service type.
        /// </summary>
        /// <typeparam name="T">The service type to resolve.</typeparam>
        /// <returns>An instance of the requested service type.</returns>
        /// <exception cref="InvalidOperationException">Thrown when the type is not registered.</exception>
        /// <exception cref="ObjectDisposedException">Thrown when the container has been disposed.</exception>
        /// <remarks>
        /// This method is optimized for high-frequency calls. Singleton resolution uses lock-free patterns.
        /// For Scoped services, use <see cref="CreateScope"/> to create a scope first.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Resolve<T>() where T : class
        {
            if (_disposed) ThrowDisposed();
            var typeId = TypeId<T>.Id;
            if (typeId <= _maxTypeId)
            {
                var index = _typeIdToIndex[typeId];
                if (index >= 0)
                    return (T)_factories[index](this);
            }
            ThrowNotRegistered<T>();
            return default;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowNotRegistered<T>() =>
            throw new InvalidOperationException($"Type '{typeof(T).Name}' is not registered");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ThrowDisposed() =>
            throw new ObjectDisposedException(nameof(Container));

        public object Resolve(Type type)
        {
            if (_disposed) ThrowDisposed();
            return ResolveByType(type);
        }

        /// <summary>
        /// Attempts to resolve an instance of the specified service type without throwing an exception.
        /// </summary>
        /// <typeparam name="T">The service type to resolve.</typeparam>
        /// <param name="instance">When this method returns, contains the resolved instance if successful; otherwise, null.</param>
        /// <returns>true if the service was successfully resolved; otherwise, false.</returns>
        public bool TryResolve<T>(out T instance) where T : class
        {
            if (_disposed)
            {
                instance = null;
                return false;
            }

            var typeId = TypeId<T>.Id;
            if (typeId <= _maxTypeId)
            {
                var index = _typeIdToIndex[typeId];
                if (index >= 0)
                {
                    // A Scoped registration resolves to a throwing factory on the root container.
                    // The try-pattern contract is to report failure, not to propagate that.
                    if (_lifetimes[index] == Lifetime.Scoped)
                    {
                        instance = null;
                        return false;
                    }

                    // No lock: the singleton wrapper installed by BuildFactories publishes with
                    // Interlocked.CompareExchange, so it is already safe. Taking _lock here would
                    // additionally hold it across arbitrary user constructor code.
                    instance = (T)_factories[index](this);
                    return true;
                }
            }
            instance = null;
            return false;
        }

        /// <summary>
        /// Creates a new scope for resolving scoped services.
        /// </summary>
        /// <returns>A new container scope that should be disposed when no longer needed.</returns>
        /// <exception cref="ObjectDisposedException">Thrown when the container has been disposed.</exception>
        /// <remarks>
        /// Scoped services will return the same instance within a single scope but different instances
        /// across different scopes. The scope must be disposed to properly clean up scoped instances.
        /// </remarks>
        public IContainerScope CreateScope() => CreateScopeCore(null);

        /// <summary>
        /// Creates a scope with registrations of its own, which <paramref name="configure"/> makes
        /// on the builder it is handed; see <see cref="IScopeBuilder"/>. Scoped semantics are those
        /// of <see cref="CreateScope()"/>: one instance per scope, released with the scope in
        /// reverse order of acquisition. With no registrations this is <see cref="CreateScope()"/>.
        /// </summary>
        public IContainerScope CreateScope(Action<IScopeBuilder> configure)
        {
            if (configure == null) throw new ArgumentNullException(nameof(configure));
            if (_disposed) ThrowDisposed();
            var locals = new ScopeBuilder(this);
            configure(locals);
            locals.Seal();
            return CreateScopeCore(locals.Count == 0 ? null : locals);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private IContainerScope CreateScopeCore(ScopeBuilder locals)
        {
            if (_disposed) ThrowDisposed();
            var scopedSlots = Volatile.Read(ref _scopedSlots) ?? BuildScopedSlots();
            var scope = new ContainerScope(this, _factories, _scopedFactories, _lifetimes, _typeIdToIndex, _maxTypeId, _singletons,
                scopedSlots, _scopedCount, locals);
            // The disposed check and the registration are one atomic step: with the check
            // outside the lock, a Dispose that ran in between had already walked the
            // outstanding scopes, and this one stayed alive, resolving scoped services from
            // a dead container.
            bool dead;
            lock (_lock)
            {
                dead = _disposed;
                if (!dead) LinkScope(scope);
            }
            if (dead)
            {
                scope.Dispose();
                ThrowDisposed();
            }
            return scope;
        }

        // Idempotent: two threads racing here compute the same map, and the count is written
        // before the array is published, so a reader that sees the array sees the count.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private int[] BuildScopedSlots()
        {
            var slots = new int[_lifetimes.Length];
            int count = 0;
            for (int i = 0; i < slots.Length; i++)
                slots[i] = _lifetimes[i] == Lifetime.Scoped ? count++ : -1;
            _scopedCount = count;
            Volatile.Write(ref _scopedSlots, slots);
            return slots;
        }

        // All of the slot bookkeeping below runs under _lock.
        private void LinkScope(ContainerScope scope)
        {
            if (_freeHead < 0)
            {
                int freed = ReclaimCollectedSlots();
                if (_freeHead < 0 || freed < _slotRefs.Length / 4)
                    GrowSlots();
            }
            int slot = _freeHead;
            _freeHead = _slotNext[slot];
            var weak = _slotRefs[slot];
            if (weak == null) _slotRefs[slot] = new WeakReference<ContainerScope>(scope);
            else weak.SetTarget(scope);
            _slotPrev[slot] = _liveTail;
            _slotNext[slot] = -1;
            if (_liveTail >= 0) _slotNext[_liveTail] = slot;
            else _liveHead = slot;
            _liveTail = slot;
            scope.TrackingSlot = slot;
        }

        private void ReleaseSlot(int slot)
        {
            int prev = _slotPrev[slot], next = _slotNext[slot];
            if (prev >= 0) _slotNext[prev] = next; else _liveHead = next;
            if (next >= 0) _slotPrev[next] = prev; else _liveTail = prev;
            _slotRefs[slot].SetTarget(null);
            _slotPrev[slot] = -1;
            _slotNext[slot] = _freeHead;
            _freeHead = slot;
        }

        // Frees the slots of scopes that were collected without being disposed. Called only
        // when no slot is free, and the arrays grow unless it freed a quarter of them, so the
        // sweep's O(slots) cost is paid at most once per that many CreateScope calls.
        private int ReclaimCollectedSlots()
        {
            int freed = 0;
            for (int slot = _liveHead; slot >= 0;)
            {
                int next = _slotNext[slot];
                if (!_slotRefs[slot].TryGetTarget(out _))
                {
                    ReleaseSlot(slot);
                    freed++;
                }
                slot = next;
            }
            return freed;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void GrowSlots()
        {
            int old = _slotRefs.Length;
            int size = Math.Max(8, old * 2);
            Array.Resize(ref _slotRefs, size);
            Array.Resize(ref _slotPrev, size);
            Array.Resize(ref _slotNext, size);
            for (int i = size - 1; i >= old; i--)
            {
                _slotPrev[i] = -1;
                _slotNext[i] = _freeHead;
                _freeHead = i;
            }
        }

        // Called by ContainerScope.Dispose: O(1), and allocation-free.
        internal void UnregisterScope(ContainerScope scope)
        {
            lock (_lock)
            {
                int slot = scope.TrackingSlot;
                if (slot < 0) return;
                scope.TrackingSlot = -1;
                // The slot is released only while it still tracks THIS scope. A scope reachable
                // only from a finalizable object loses its (short) weak target in a collection,
                // and the sweep may reclaim its slot — and CreateScope reuse it — before the
                // finalizer disposes the scope. Releasing then would untrack the slot's new
                // owner, or push a slot already on the free list a second time.
                if (!_slotRefs[slot].TryGetTarget(out var tracked) || !ReferenceEquals(tracked, scope))
                    return;
                ReleaseSlot(slot);
            }
        }

        private void DisposeOutstandingScopes()
        {
            // Oldest first, as the list of handles was walked. Each scope is unlinked under
            // _lock and disposed outside it, because ContainerScope.Dispose runs arbitrary user
            // Dispose() code; scoped instances are released before the singletons they depend on.
            while (true)
            {
                ContainerScope scope;
                lock (_lock)
                {
                    int slot = _liveHead;
                    if (slot < 0) return;
                    if (_slotRefs[slot].TryGetTarget(out scope))
                        scope.TrackingSlot = -1;
                    ReleaseSlot(slot);
                }
                if (scope == null) continue;   // collected without being disposed
                try
                {
                    scope.Dispose();
                }
                catch (Exception e)
                {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    UnityEngine.Debug.LogError($"Error disposing scope: {e}");
#else
                    UnityEngine.Debug.LogError($"Error disposing scope: {e.Message}");
#endif
                }
            }
        }

        /// <summary>
        /// Checks whether a service type is registered in the container.
        /// </summary>
        /// <typeparam name="T">The service type to check.</typeparam>
        /// <returns>true if the type is registered; otherwise, false.</returns>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsRegistered<T>() where T : class
        {
            var typeId = TypeId<T>.Id;
            return typeId <= _maxTypeId && _typeIdToIndex[typeId] >= 0;
        }

        /// <summary>
        /// Checks whether a service type is registered in the container using a Type parameter.
        /// </summary>
        /// <param name="type">The service type to check.</param>
        /// <returns>true if the type is registered; otherwise, false.</returns>
        /// <summary>Whether a <see cref="TypeRegistry"/> id is registered here, without hashing a Type.</summary>
        internal bool IsRegisteredId(int typeId) => typeId <= _maxTypeId && _typeIdToIndex[typeId] >= 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsRegistered(Type type)
        {
            var typeId = TypeRegistry.GetId(type);
            return typeId <= _maxTypeId && _typeIdToIndex[typeId] >= 0;
        }

        /// <summary>
        /// Hands the disposal of <paramref name="instance"/> (by reference) to the caller: this
        /// container no longer disposes it. For an owner that cleans the instance up itself, while
        /// this container and the dependencies it serves are still alive, so the instance is
        /// disposed once and in its own OnDispose can still use them. True when this container
        /// would have disposed it. A teardown-time call, linear in the number of disposables.
        /// </summary>
        internal bool ReleaseOwnership(object instance)
        {
            if (instance == null) return false;
            lock (_lock)
            {
                var owned = _disposalStack.ToArray(); // top first
                if (Array.FindIndex(owned, o => ReferenceEquals(o, instance)) < 0) return false;
                // Every entry: one object can be owned under two keys (see Dispose).
                _disposalStack.Clear();
                for (int i = owned.Length - 1; i >= 0; i--)
                    if (!ReferenceEquals(owned[i], instance)) _disposalStack.Push(owned[i]);
                return true;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;

            object[] pending;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;

                // Drain the stack into a local snapshot (still LIFO) and run the Dispose calls
                // outside _lock. User Dispose() implementations are arbitrary code; running them
                // under the container-wide lock lets any service that resolves — or that waits on
                // a thread which resolves — deadlock the whole container.
                pending = new object[_disposalStack.Count];
                for (int i = 0; i < pending.Length; i++)
                    pending[i] = _disposalStack.Pop();
            }

            // pending is newest first: its deepest position is where each object was first owned.
            DropRepeatOwnership(pending, newestFirst: true);

            // Scoped instances go first: they may hold references to the singletons below.
            DisposeOutstandingScopes();

            for (int i = 0; i < pending.Length; i++)
            {
                try
                {
                    if (pending[i] != null) DisposeOwned(pending[i]);
                }
                // FRAMEWORK DESIGN: broad catch is required here. Container disposal
                // must continue draining the stack even if one service's Dispose throws —
                // otherwise a single bad service leaks every disposable below it on the stack.
                catch (Exception e)
                {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    UnityEngine.Debug.LogError($"Error disposing service: {e}");
                    StradaLog.LogError($"Error disposing service: {e}", LogModule.DI);
#else
                    // Both sinks must carry the same redaction level: StradaLog buffers entries
                    // and forwards them to subscribers (crash reporters, in-game consoles), so
                    // interpolating the full exception here would undo the redaction above.
                    UnityEngine.Debug.LogError($"Error disposing service: {e.Message}");
                    StradaLog.LogError($"Error disposing service: {e.Message}", LogModule.DI);
#endif
                }
            }

            for (int i = 0; i < _singletons.Length; i++)
                _singletons[i] = null;
        }

        // Runs an owned instance's [DeConstruct] methods, then its Dispose (M01-06). Whoever
        // takes an instance over with ReleaseOwnership does the same.
        private static void DisposeOwned(object instance)
        {
            LifecycleProcessor.InvokeDeConstruct(instance);
            (instance as IDisposable)?.Dispose();
        }

        // Whether this container must keep an instance it owns, to dispose it or to run its
        // [DeConstruct] methods. Asked once per owned instance, when it is published; a type
        // registration's plan already knows, so only a factory's or an instance's type is looked up.
        private static bool NeedsDisposal(object instance, ConstructorPlan plan) =>
            instance is IDisposable ||
            (plan != null ? plan.HasDeConstruct : instance != null && LifecycleProcessor.HasDeConstruct(instance.GetType()));

        /// <summary>
        /// Clears the source-generated <see cref="DirectFactory{T}"/> delegate for every type this
        /// container registered.
        /// </summary>
        /// <remarks>
        /// <para>
        /// <see cref="DirectFactory{T}"/> is process-global static state that the generated
        /// initializer populates exactly once per app run, so this is deliberately NOT part of
        /// <see cref="Dispose"/>: clearing it there would permanently disable source-generated
        /// factories for every container built afterwards. Call this only from a test teardown or
        /// editor reset that also re-runs the generated initializer.
        /// </para>
        /// </remarks>
        public void ClearDirectFactories()
        {
            for (int i = 0; i < _registeredCount; i++)
            {
                ClearFactory(_registeredTypes[i]);
                // Factories are selected by implementation type, so that is what has to be
                // cleared too; the service key alone would leave the one actually in use.
                var impl = _registeredImplementationTypes[i];
                if (impl != null && impl != _registeredTypes[i])
                    ClearFactory(impl);
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal object ResolveByIndex(int index)
        {
            // Reached from compiled factories and from ContainerScope whenever a parent singleton
            // slot is null. Dispose() nulls every slot, so without this check a scope that outlives
            // its container silently re-creates singletons onto an already-drained disposal stack.
            if (_disposed) ThrowDisposed();
            return _factories[index](this);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        object IIndexResolver.ResolveByIndex(int index) => ResolveByIndex(index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private object ResolveByType(Type type)
        {
            var typeId = TypeRegistry.GetId(type);
            if (typeId <= _maxTypeId)
            {
                var index = _typeIdToIndex[typeId];
                if (index >= 0)
                {
                    // Deliberately lock-free, matching Resolve<T>(). The singleton wrapper
                    // publishes with Interlocked.CompareExchange, so the old container-wide lock
                    // bought nothing except serialising every Resolve(Type) call and holding the
                    // lock across arbitrary user constructor code.
                    return _factories[index](this);
                }
            }
            throw new InvalidOperationException($"Type '{type.Name}' is not registered");
        }

        // The index of the registration a type id names, -1 when none does (an id past the
        // table, including int.MaxValue, the id of every value type).
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private int IndexOfId(int typeId) => typeId <= _maxTypeId ? _typeIdToIndex[typeId] : -1;

        // RegisterSelf's second key is another name for the first registration: its type id
        // leads to that registration's index, so both keys share one factory and one
        // singleton slot, in this container and in every scope of it (M01-08).
        private void MapAliases(Registration[] byIndex)
        {
            for (int i = 0; i < byIndex.Length; i++)
            {
                if (byIndex[i].AliasOf == null) continue;
                _typeIdToIndex[byIndex[i].TypeId] = _typeIdToIndex[ResolveAlias(byIndex, byIndex[i]).TypeId];
            }
        }

        /// <summary>
        /// Rejects Singleton -> Scoped constructor edges before they become a confusing runtime failure.
        /// </summary>
        /// <remarks>
        /// A singleton is built by the root container, which has no scope, so the scoped dependency
        /// resolves through the root's throwing factory and the caller sees "Cannot resolve scoped
        /// type from root container. Use CreateScope() first." on a type they resolved from a scope.
        /// The graph can never resolve, so failing at Build() with the real reason is strictly better.
        /// </remarks>
        private void DetectCaptiveDependencies(Registration[] byIndex, int implicitSelf)
        {
            // Nothing to catch without a scoped registration; skip the constructor walk.
            bool anyScoped = false;
            for (int i = 0; i < byIndex.Length; i++) if (byIndex[i].Lifetime == Lifetime.Scoped) { anyScoped = true; break; }
            if (!anyScoped) return;

            for (int i = 0; i < byIndex.Length; i++)
            {
                var registration = byIndex[i];

                if (registration.Lifetime != Lifetime.Singleton ||
                    registration.Factory != null ||
                    registration.Instance != null ||
                    registration.AliasOf != null)
                    continue;

                var plan = PlanOf(registration);
                var ids = plan.ParameterTypeIds;
                for (int p = 0; p < ids.Length; p++)
                {
                    int depIndex = IndexOfId(ids[p]);
                    if (depIndex < 0) continue;
                    var dep = byIndex[depIndex];
                    if (dep.AliasOf != null) dep = ResolveAlias(byIndex, dep, implicitSelf);
                    if (dep.Lifetime == Lifetime.Scoped)
                    {
                        throw new InvalidOperationException(
                            $"Captive dependency: Singleton '{_registeredTypes[i].Name}' cannot depend on Scoped " +
                            $"'{plan.Parameters[p].ParameterType.Name}'. Register the dependent as Scoped, or the dependency as Singleton.");
                    }
                }
            }
        }

        private void DetectCircularDependencies(Registration[] byIndex, int implicitSelf)
        {
            // Marks live on the registrations themselves (ContainerBuilder.Build serialises
            // builds of one builder, which share them) and are cleared on the way out.
            try
            {
                for (int i = 0; i < byIndex.Length; i++)
                {
                    var registration = byIndex[i];
                    if (registration.Factory != null || registration.Instance != null || registration.AliasOf != null)
                        continue;
                    if (registration.VisitState == 0)
                        DetectCycle(byIndex, implicitSelf, _registeredTypes[i], registration);
                }
            }
            finally
            {
                for (int i = 0; i < byIndex.Length; i++) byIndex[i].VisitState = 0;
            }
        }

        private void DetectCycle(Registration[] byIndex, int implicitSelf, Type serviceType, Registration registration)
        {
            if (registration.VisitState == 2)
                return;

            if (registration.VisitState == 1)
                throw new InvalidOperationException($"Circular dependency detected involving type '{serviceType.Name}'");

            registration.VisitState = 1;

            var plan = PlanOf(registration);
            var ids = plan.ParameterTypeIds;

            for (int p = 0; p < ids.Length; p++)
            {
                // The one build-time "not registered" check, for every type registration
                // whichever factory will build it: a generated factory used to skip it, so its
                // type built cleanly and failed at the first resolve (M01-07). IContainer is
                // the container's own self registration.
                int depIndex = IndexOfId(ids[p]);
                if (depIndex < 0)
                {
                    var paramType = plan.Parameters[p].ParameterType;
                    if (paramType == typeof(IContainer)) continue;
                    throw MissingDependency(paramType, registration.ImplementationType);
                }

                // A dependency already walked to the end (VisitState 2) has nothing left to
                // report, and the call would return at once: skipped here, where a graph that
                // shares a dependency among many types meets it once per type. An open one
                // (VisitState 1) is still entered, which is what reports the cycle.
                var depReg = byIndex[depIndex];
                if (depReg.AliasOf != null) depReg = ResolveAlias(byIndex, depReg, implicitSelf);
                if (depReg.VisitState != 2 && depReg.Factory == null && depReg.Instance == null)
                    DetectCycle(byIndex, implicitSelf, depReg.ServiceType, depReg);
            }

            registration.VisitState = 2;
        }

        // The constructor plan of a type registration, looked up once per registration and
        // shared by every pass that needs it. A registration made through ContainerBuilder
        // carries its implementation type's TypeMeta, so even that one lookup hashes nothing.
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static ConstructorPlan PlanOf(Registration registration) =>
            registration.Plan ??= registration.ImplementationMeta?.Plan ?? ConstructorPlan.For(registration.ImplementationType);

        private static readonly Func<IIndexResolver, object> ScopedFromRoot =
            _ => throw new InvalidOperationException("Cannot resolve scoped type from root container. Use CreateScope() first.");

        // Each kind of slot is made by its own method, so a registration pays only for the
        // closure of its own kind: built inline, every closure's captured variables shared one
        // display class per loop iteration, allocated for every registration whatever its kind.
        private void BuildFactories(Registration[] byIndex)
        {
            // The dependency indices of every constructor call in this container, in one array:
            // each TypeFactory owns the run starting at its offset. One allocation per build
            // instead of one per registration.
            int paramTotal = 0;
            for (int index = 0; index < byIndex.Length; index++)
            {
                var reg = byIndex[index];
                if (reg.AliasOf == null && reg.Instance == null && reg.Factory == null)
                    paramTotal += PlanOf(reg).Parameters.Length;
            }
            var depIndices = paramTotal == 0 ? System.Array.Empty<int>() : new int[paramTotal];
            int depOffset = 0;

            for (int index = 0; index < byIndex.Length; index++)
            {
                var reg = byIndex[index];
                _lifetimes[index] = reg.Lifetime;

                if (reg.AliasOf != null)
                {
                    // Unreachable by type id: MapAliases pointed the alias's key at its
                    // target's index. This slot only has to be harmless.
                    var targetIndex = _typeIdToIndex[ResolveAlias(byIndex, reg).TypeId];
                    _lifetimes[index] = Lifetime.Transient;
                    _factories[index] = AliasSlot(targetIndex);
                    continue;
                }

                Func<IIndexResolver, object> rawFactory;

                // True when the container itself constructs the instance, and therefore owns
                // its disposal. For a RegisterInstance'd object the caller already handed us a
                // live instance; it is pushed onto the disposal stack once, here, unless the
                // caller registered it as one it keeps ownership of.
                bool containerOwnsInstance = reg.Instance == null;
                // The constructor plan of a type registration, which also answers the lifecycle
                // questions for it; null for factory and instance registrations.
                ConstructorPlan typePlan = null;

                if (reg.Instance != null)
                {
                    // The container's own self registration is skipped: it never disposes itself.
                    if (reg.DisposeWithContainer && !ReferenceEquals(reg.Instance, this) && NeedsDisposal(reg.Instance, null))
                    {
                        lock (_lock) _disposalStack.Push(reg.Instance);
                    }
                    rawFactory = InstanceSlot(reg.Instance);
                }
                else if (reg.Factory != null)
                {
                    rawFactory = UserFactorySlot(reg.Factory, _registeredTypes[index]);
                }
                else
                {
                    typePlan = PlanOf(reg);
                    rawFactory = TypeSlot(index, reg, typePlan, byIndex, depIndices, depOffset);
                    depOffset += typePlan.Parameters.Length;
                }

                if (reg.Lifetime == Lifetime.Singleton)
                {
                    _factories[index] = SingletonSlot(index, rawFactory, containerOwnsInstance, typePlan);
                }
                else if (reg.Lifetime == Lifetime.Scoped)
                {
                    _factories[index] = ScopedFromRoot;
                    _scopedFactories[index] = rawFactory;
                }
                else
                {
                    // Transient: opt-in disposal tracking via [TrackTransientDisposal] attribute
                    // The plan, when the build passes already looked one up for this
                    // registration, answers the attribute question for free. A factory or
                    // instance registration has no plan — its type may be an interface, which
                    // has no constructor to plan — and still pays the cached lookup.
                    var plan = reg.Plan;
                    bool trackDisposal;
                    if (plan != null)
                    {
                        trackDisposal = plan.TrackTransientDisposal;
                    }
                    else
                    {
                        var typeForAttrCheck = reg.ImplementationType ?? reg.ServiceType;
                        trackDisposal = typeForAttrCheck != null && TracksTransientDisposal(typeForAttrCheck);
                    }

                    _factories[index] = trackDisposal ? TrackedTransientSlot(rawFactory) : rawFactory;
                }
            }
        }

        private static Func<IIndexResolver, object> AliasSlot(int targetIndex) =>
            resolver => resolver.ResolveByIndex(targetIndex);

        private static Func<IIndexResolver, object> InstanceSlot(object instance) => _ => instance;

        private Func<IIndexResolver, object> UserFactorySlot(Func<IContainer, object> userFactory, Type serviceType)
        {
            return resolver =>
            {
                // Re-entrancy guard: see t_activeFactories. The delegate instance is unique
                // per registration, so it also distinguishes two containers that register
                // the same service type.
                var active = t_activeFactories;
                if (active == null)
                {
                    active = new List<object>(4);
                    t_activeFactories = active;
                }

                for (int i = 0; i < active.Count; i++)
                {
                    if (ReferenceEquals(active[i], userFactory))
                        ThrowFactoryCycle(serviceType);
                }

                active.Add(userFactory);
                try
                {
                    // Hand the factory the resolver that is actually resolving it, so a
                    // factory invoked from a scope can reach that scope's Scoped services.
                    return userFactory(resolver as IContainer ?? this);
                }
                finally
                {
                    active.RemoveAt(active.Count - 1);
                }
            };
        }

        // The construction of a type registration: the generated factory when there is one,
        // else the container's own constructor call, plus [Inject] members and [PostConstruct]
        // when the type has them.
        private Func<IIndexResolver, object> TypeSlot(int index, Registration reg, ConstructorPlan plan, Registration[] byIndex,
            int[] depIndices, int depOffset)
        {
            // The generated factory is looked up by the IMPLEMENTATION the user
            // registered, not by the service key. The generated initializer registers
            // DirectFactory<Concrete> for every [AutoRegister] class (it used to register
            // DirectFactory<Interface> for its declared `As` type too); keying on the
            // interface meant Register<IService, ServiceB>() still produced ServiceA
            // whenever ServiceA's generated factory had claimed IService first, so an
            // explicit override, an alternative implementation or a test double was
            // silently ignored wherever the generator ran (DI-06).
            var implementationType = reg.ImplementationType ?? _registeredTypes[index];
            _registeredImplementationTypes[index] = implementationType;
            var directFactory = TryGetDirectFactory(implementationType);

            // Decided here, once: a registration that asks for member injection but whose
            // type has no [Inject] member resolves exactly as a plain one. The plan says
            // whether the type has [PostConstruct] methods, so a type without any pays nothing.
            bool injectMembers = reg.InjectMembers && InjectionProcessor.HasInjectableMembers(implementationType);
            bool postConstruct = plan.HasPostConstruct;

            // The common case, a plain constructor: one object is the constructor call, its
            // first-construction cycle guard and that guard's key.
            if (directFactory == null && !injectMembers && !postConstruct)
                return new TypeFactory(implementationType, plan, _typeIdToIndex, _maxTypeId, byIndex, depIndices, depOffset, guardFirst: true).Invoke;

            var construct = directFactory ??
                new TypeFactory(implementationType, plan, _typeIdToIndex, _maxTypeId, byIndex, depIndices, depOffset, guardFirst: false).Invoke;
            // One key per registration, not the Type: two containers that both register
            // the same type must be able to resolve each other's instance from inside a
            // construction without being mistaken for a cycle. The user-factory guard
            // keys on the delegate for the same reason.
            var guardKey = new object();
            return injectMembers || postConstruct
                ? MemberInjectingSlot(construct, implementationType, guardKey, injectMembers, postConstruct)
                : FirstConstructionGuardSlot(index, construct, implementationType, guardKey);
        }

        private Func<IIndexResolver, object> MemberInjectingSlot(Func<IIndexResolver, object> construct, Type constructedType,
            object guardKey, bool injectMembers, bool postConstruct)
        {
            // Neither the generated factory nor the compiled constructor call
            // touches [Inject] members or [PostConstruct] methods. The pattern base
            // classes (Controller, Service) receive their container, World and
            // EventBus through an [Inject] method, so without this step a controller
            // registered through a module resolved with every framework property
            // null; and [PostConstruct] was never called at all (M01-06). It runs
            // after member injection, so it sees every dependency.
            //
            // The cycle guard stays for good here: an [Inject] member of the type's
            // own service (or a ring of them) re-enters this factory before the
            // singleton is published, and build-time detection does not see members.
            return resolver =>
            {
                var active = EnterConstruction(guardKey, constructedType);
                object instance = null;
                bool opening = false;
                try
                {
                    instance = construct(resolver);
                    if (injectMembers) InjectionProcessor.Inject(instance, resolver as IContainer ?? this);
                    opening = postConstruct;
                    if (postConstruct) LifecycleProcessor.InvokePostConstruct(instance);
                    return instance;
                }
                catch
                {
                    // The constructor ran but the object never reached the caller or
                    // the disposal stack: release what it acquired. Once a
                    // [PostConstruct] has started, a base one may have opened
                    // something, so its [DeConstruct] methods run too.
                    try
                    {
                        if (opening) DisposeOwned(instance);
                        else (instance as IDisposable)?.Dispose();
                    }
                    catch { /* the original failure is the one to report */ }
                    throw;
                }
                finally
                {
                    active.RemoveAt(active.Count - 1);
                }
            };
        }

        private Func<IIndexResolver, object> FirstConstructionGuardSlot(int index, Func<IIndexResolver, object> construct,
            Type constructedType, object guardKey)
        {
            // A constructor cycle is caught at Build() only when the builder
            // validates (ValidateOnBuild); without it the first resolve recursed
            // until the stack overflowed, which nothing can catch. The first
            // construction is guarded instead. A constructor graph that completed
            // once cannot cycle, so after the first success the guard swaps itself
            // out of every slot that holds it and later resolves pay nothing; a
            // failure leaves it in place.
            Func<IIndexResolver, object> guarded = null;
            guarded = resolver =>
            {
                var active = EnterConstruction(guardKey, constructedType);
                object instance;
                try { instance = construct(resolver); }
                finally { active.RemoveAt(active.Count - 1); }
                if (ReferenceEquals(_factories[index], guarded)) _factories[index] = construct;
                if (ReferenceEquals(_scopedFactories[index], guarded)) _scopedFactories[index] = construct;
                return instance;
            };
            return guarded;
        }

        private Func<IIndexResolver, object> SingletonSlot(int index, Func<IIndexResolver, object> rawFactory,
            bool containerOwnsInstance, ConstructorPlan typePlan)
        {
            return _ =>
            {
                var instance = Volatile.Read(ref _singletons[index]);
                if (instance != null) return instance;

                instance = rawFactory(this);

                // Publication, ownership and the disposal check are ONE critical
                // section, under the same lock Dispose() drains the stack with. The
                // old lock-free CAS published first and checked afterwards, so a
                // factory still running when the container was disposed handed its
                // result to the caller and never disposed it (DI-03), and a second
                // resolver that lost the CAS returned the winner's object without
                // ever checking that the container was still alive. Creation stays
                // outside the lock; only the publish is serialised, once per
                // singleton.
                object published;
                object duplicate = null;
                bool dead;
                lock (_lock)
                {
                    dead = _disposed;
                    var existing = _singletons[index];
                    if (dead)
                    {
                        published = null;
                    }
                    else if (existing != null)
                    {
                        published = existing;
                        duplicate = instance;
                    }
                    else
                    {
                        Volatile.Write(ref _singletons[index], instance);
                        published = instance;
                        // Skipped for RegisterInstance: that object is already on the
                        // stack from build time, and pushing it again disposed it twice.
                        if (containerOwnsInstance && NeedsDisposal(instance, typePlan))
                            _disposalStack.Push(instance);
                    }
                }

                // A candidate that is never published is released the way an owned one
                // is at teardown: its [DeConstruct] methods, then Dispose. Only Dispose
                // ran, so a [PostConstruct] that opened something was never matched.
                if (dead)
                {
                    if (containerOwnsInstance && instance != null)
                    {
                        try { DisposeOwned(instance); } catch (Exception e) { UnityEngine.Debug.LogException(e); }
                    }
                    ThrowDisposed();
                }
                // The loser releases only an object of its own making. For a
                // RegisterInstance'd service both racers hold the SAME object, and
                // disposing the "duplicate" disposed the published instance.
                if (containerOwnsInstance && duplicate != null && !ReferenceEquals(duplicate, published))
                    DisposeOwned(duplicate);

                return published;
            };
        }

        private Func<IIndexResolver, object> TrackedTransientSlot(Func<IIndexResolver, object> rawFactory)
        {
            return resolver =>
            {
                var instance = rawFactory(resolver ?? this);
                if (instance is IDisposable d)
                {
                    // Bill the instance to whoever resolved it. Routing every tracked
                    // transient to the container's stack retains it for the container's
                    // lifetime even when a short-lived scope created it, which is the
                    // unbounded growth this opt-in attribute exists to bound.
                    if (resolver is ContainerScope scope)
                    {
                        scope.TrackDisposable(d);
                    }
                    else
                    {
                        // Decide under the lock, dispose outside it (user code).
                        bool dead;
                        lock (_lock)
                        {
                            dead = _disposed;
                            if (!dead) _disposalStack.Push(d);
                        }
                        if (dead) { d.Dispose(); ThrowDisposed(); }
                    }
                }
                return instance;
            };
        }

        /// <summary>
        /// Whether this container owns <paramref name="instance"/> (it is on the disposal stack: a
        /// singleton or a registered instance). A scope asks before taking ownership of what one
        /// of its factories returned. Disposables only; walks the stack, no allocation.
        /// </summary>
        internal bool OwnsDisposable(object instance)
        {
            if (!(instance is IDisposable)) return false;
            lock (_lock)
            {
                foreach (var owned in _disposalStack)
                    if (ReferenceEquals(owned, instance)) return true;
            }
            return false;
        }

        // Scratch for DropRepeatOwnership past the in-place threshold, kept per thread and
        // cleared after use, so a scope's teardown allocates nothing in steady state.
        [ThreadStatic] private static HashSet<object> t_seenOwned;

        /// <summary>
        /// One object can be owned more than once: an instance registered under two keys, or a
        /// factory that returns another registration's instance. It is released once, where it
        /// was first owned: everything built on it was owned later, so it is still released
        /// after all of that. Every later repeat in <paramref name="owned"/> is set to null.
        /// Decided at teardown, so resolving pays nothing for it; a short list (the common case)
        /// is scanned in place and a long one through a per-thread set that is reused: neither
        /// allocates in steady state.
        /// </summary>
        internal static void DropRepeatOwnership<T>(IList<T> owned, bool newestFirst) where T : class
        {
            int n = owned.Count;
            if (n < 2) return;
            if (n <= 32)
            {
                for (int k = 0; k < n; k++)
                {
                    var item = owned[newestFirst ? n - 1 - k : k];
                    if (item == null) continue;
                    for (int m = k + 1; m < n; m++)
                    {
                        int j = newestFirst ? n - 1 - m : m;
                        if (ReferenceEquals(owned[j], item)) owned[j] = null;
                    }
                }
                return;
            }
            var seen = t_seenOwned ??= new HashSet<object>(Pooling.ReferenceEqualityComparer<object>.Instance);
            try
            {
                for (int k = 0; k < n; k++)
                {
                    int i = newestFirst ? n - 1 - k : k;
                    if (owned[i] != null && !seen.Add(owned[i])) owned[i] = null;
                }
            }
            finally { seen.Clear(); }
        }

        // Marks a registration as under construction on this thread, through the same
        // thread-static list the user-factory guard uses; throws if it already is. The caller
        // removes the last entry when the construction ends.
        internal static List<object> EnterConstruction(object key, Type constructedType)
        {
            var active = t_activeFactories;
            if (active == null)
            {
                active = new List<object>(4);
                t_activeFactories = active;
            }
            for (int i = 0; i < active.Count; i++)
            {
                if (ReferenceEquals(active[i], key))
                    ThrowConstructionCycle(constructedType);
            }
            active.Add(key);
            return active;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void ThrowConstructionCycle(Type implementationType) =>
            throw new InvalidOperationException(
                $"Circular dependency detected: '{implementationType.Name}' is resolved again while it is still being " +
                "constructed, through a constructor parameter or an [Inject] member.");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowFactoryCycle(Type serviceType) =>
            throw new InvalidOperationException(
                $"Circular dependency detected: the factory registered for '{serviceType.Name}' re-entered itself " +
                "while resolving its own dependencies. Factory delegates are opaque to build-time cycle detection.");

        private Func<IIndexResolver, object> TryGetDirectFactory(Type serviceType)
        {
            // A dictionary lookup. This used to go through GetMethod + MakeGenericMethod +
            // Invoke for EVERY registration, which was most of what a Build() with a hundred
            // types spent its time on.
            if (!DirectFactoryTable.TryGet(serviceType, out var factory)) return null;
            var container = this;
            return resolver => factory(resolver is IContainer c ? c : container);
        }

        /// <summary>
        /// Where a compiled constructor call (<see cref="ConstructorPlan.Activator"/>) finds its
        /// arguments in the calling container: argument i is <c>Constants[i]</c> when
        /// <c>Indices[Offset + i]</c> is negative (a registered instance), and otherwise
        /// <c>resolver.ResolveByIndex(Indices[Offset + i])</c>.
        /// </summary>
        internal abstract class ActivatorArgs
        {
            /// <summary>The container's dependency indices, one array for all its constructor calls.</summary>
            public readonly int[] Indices;
            public readonly int Offset;
            /// <summary>Null unless a dependency is a registered instance; indexed by parameter position.</summary>
            public object[] Constants;

            protected ActivatorArgs(int[] indices, int offset) { Indices = indices; Offset = offset; }
        }

        /// <summary>
        /// The constructor call of one type registration in one container. It starts as
        /// reflection and moves to the type's compiled call (<see cref="ConstructorPlan.Activator"/>)
        /// once the type has been built often enough, in any container, to have one. Build()
        /// used to compile an expression tree per registration up front, and later per
        /// container at the fourth resolve; both cost tens of microseconds per type on Mono.
        /// A runtime that does not compile dynamic code (IL2CPP) stays on reflection: see
        /// <see cref="ConstructorPlan.CompilesCalls"/>. The dependency check still happens here,
        /// at build time.
        /// </summary>
        /// <remarks>
        /// It also guards its own first construction against a constructor cycle, which
        /// build-time validation catches only when the builder validates: without the guard the
        /// first resolve recursed until the stack overflowed, which nothing can catch. A
        /// constructor graph that completed once cannot cycle, so the guard is dropped after the
        /// first success; a failure leaves it in place. The object itself is the guard's key:
        /// one per registration, so two containers that register the same type can resolve each
        /// other's instance from inside a construction without being mistaken for a cycle.
        /// </remarks>
        private sealed class TypeFactory : ActivatorArgs
        {
            private readonly ConstructorPlan _plan;
            private readonly Type _implType;
            // A constructor parameter with no registration. Build-time validation
            // (ValidateOnBuild) rejects it at Build(); with validation off the same error is
            // thrown here, at the first resolve.
            private readonly Type _missing;
            // Read and written with Volatile everywhere except the constructor. It was a volatile
            // field, which made the constructor's store a full memory barrier on IL2CPP (one per
            // type registration per build); the object is not yet reachable from another thread
            // there, and the container that holds it is published after it is built.
            private bool _guarded;
            // The compiled call, once the guard is down and the type has one: the whole
            // steady-state path is this field and the call.
            private Func<IIndexResolver, ActivatorArgs, object> _fast;
            // The reflection call's argument array, between constructions (see Construct).
            private object[] _args;

            // Fills its run of depIndices (Parameters.Length entries from depOffset).
            public TypeFactory(Type implType, ConstructorPlan plan, int[] typeIdToIndex, int maxTypeId, Registration[] byIndex,
                int[] depIndices, int depOffset, bool guardFirst)
                : base(depIndices, depOffset)
            {
                _implType = implType;
                _plan = plan;
                _guarded = guardFirst;
                var ids = plan.ParameterTypeIds;
                // The constants array exists only for a dependency that was registered as an
                // instance: most graphs have none, and this runs once per registration per build.
                for (int i = 0; i < ids.Length; i++)
                {
                    // By id, not by Type: the plan holds each parameter's TypeRegistry id and
                    // the table is indexed by it. A value-type parameter carries id
                    // int.MaxValue, which is past every table, so it still lands on the same
                    // "not registered" message.
                    int depIndex = ids[i] <= maxTypeId ? typeIdToIndex[ids[i]] : -1;
                    if (depIndex < 0)
                    {
                        _missing = plan.Parameters[i].ParameterType;
                        return;
                    }
                    var depReg = byIndex[depIndex];
                    if (depReg.Instance != null)
                    {
                        (Constants ??= new object[ids.Length])[i] = depReg.Instance;
                        depIndices[depOffset + i] = -1;
                    }
                    else depIndices[depOffset + i] = depIndex;
                }
            }

            public object Invoke(IIndexResolver resolver)
            {
                var fast = _fast;
                if (fast != null) return fast(resolver, this);
                return InvokeSlow(resolver);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private object InvokeSlow(IIndexResolver resolver)
            {
                if (_missing != null) throw MissingDependency(_missing, _implType);
                if (!Volatile.Read(ref _guarded)) return Construct(resolver);

                var active = EnterConstruction(this, _implType);
                object instance;
                try { instance = Construct(resolver); }
                finally { active.RemoveAt(active.Count - 1); }
                Volatile.Write(ref _guarded, false);
                return instance;
            }

            private object Construct(IIndexResolver resolver)
            {
                var activator = _plan.Activator;
                if (activator != null)
                {
                    if (!Volatile.Read(ref _guarded)) { _fast = activator; _args = null; }
                    return activator(resolver, this);
                }
                int count = _plan.Parameters.Length;
                object instance;
                if (count == 0)
                {
                    instance = _plan.Construct(null);
                }
                else
                {
                    // The argument array is this registration's own, reused while no other
                    // construction holds it: taken out of the field for the call, so a
                    // construction on another thread, or one re-entered from inside this one,
                    // finds the field empty and uses a new array instead of sharing this one.
                    // Where no call is ever compiled (IL2CPP) this is the steady-state path,
                    // and it allocates nothing but the object. A construction that throws
                    // drops its array: the next one makes another.
                    var args = Interlocked.Exchange(ref _args, null) ?? new object[count];
                    for (int i = 0; i < count; i++)
                    {
                        int index = Indices[Offset + i];
                        args[i] = index < 0 ? Constants[i] : resolver.ResolveByIndex(index);
                    }
                    instance = _plan.Construct(args);
                    // Not kept alive by the spare array.
                    for (int i = 0; i < count; i++) args[i] = null;
                    Volatile.Write(ref _args, args);
                }
                // Counted once the construction completed: a constructor that keeps failing
                // (a cycle, a throwing body) never earns a compiled call.
                _plan.CountConstruction();
                return instance;
            }
        }

        /// <summary>The one "not registered" error, for the build-time validation and the first-resolve check alike.</summary>
        internal static InvalidOperationException MissingDependency(Type dependency, Type implementation) =>
            new InvalidOperationException($"Dependency '{dependency.Name}' not registered for '{implementation.Name}'");

        /// <summary>
        /// The registration an alias (RegisterSelf's second key) stands for. The registration
        /// at <paramref name="hidden"/> (the implicit self registration, during validation)
        /// counts as not registered.
        /// </summary>
        private Registration ResolveAlias(Registration[] byIndex, Registration registration, int hidden = -1)
        {
            for (int hops = 0; registration.AliasOf != null; hops++)
            {
                int index = hops <= byIndex.Length ? IndexOfId(TypeRegistry.GetId(registration.AliasOf)) : -1;
                if (index < 0 || index == hidden)
                    throw new InvalidOperationException($"'{registration.ServiceType.Name}' is registered as another name for '{registration.AliasOf.Name}', which is not registered");
                registration = byIndex[index];
            }
            return registration;
        }

        /// <summary>
        /// What the container needs to know about a type to construct it, reflected once per
        /// process. Every Build() used to call GetConstructors/GetParameters/IsDefined for
        /// each registration — the detectors in ContainerBuilder and the factory each did it
        /// again — which was most of a hundred-type build.
        /// </summary>
        internal sealed class ConstructorPlan
        {
            public readonly ConstructorInfo Constructor;
            public readonly ParameterInfo[] Parameters;
            /// <summary>TypeRegistry id of each parameter type (int.MaxValue for a value type), so a build does not look them up again.</summary>
            public readonly int[] ParameterTypeIds;
            public readonly bool TrackTransientDisposal;
            /// <summary>Whether the type (or a base class) has a [PostConstruct] method to run after construction.</summary>
            public readonly bool HasPostConstruct;
            /// <summary>Whether the type (or a base class) has a [DeConstruct] method to run before it is disposed.</summary>
            public readonly bool HasDeConstruct;

            private ConstructorPlan(Type type, ConstructorInfo constructor, ParameterInfo[] parameters, bool track)
            {
                Constructor = constructor; Parameters = parameters; TrackTransientDisposal = track;
                HasPostConstruct = LifecycleProcessor.HasPostConstruct(type);
                HasDeConstruct = LifecycleProcessor.HasDeConstruct(type);
                ParameterTypeIds = new int[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                    ParameterTypeIds[i] = TypeRegistry.GetId(parameters[i].ParameterType);
            }

            /// <summary>
            /// The type's plan, made once per process. Kept on the type's <see cref="TypeMeta"/>,
            /// the same entry that holds its id, so a builder that already holds that entry
            /// reaches the plan without hashing the Type again.
            /// </summary>
            public static ConstructorPlan For(Type type) => TypeRegistry.MetaOf(type).Plan;

            internal static ConstructorPlan Create(Type type)
            {
                var ctor = FindBestConstructor(type);
                var plan = new ConstructorPlan(type, ctor, ctor.GetParameters(),
                    type.IsDefined(typeof(Strada.Core.DI.Attributes.TrackTransientDisposalAttribute), inherit: true));
                return plan;
            }

            // The source-generated call of this plan's constructor (GeneratedConstructors), used
            // wherever the constructor would otherwise be called through ConstructorInfo.Invoke.
            private Func<object[], object> _generated;

            /// <summary>The generated constructor call, or null: reflection then calls the constructor.</summary>
            internal Func<object[], object> Generated
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => Volatile.Read(ref _generated);
            }

            /// <summary>
            /// Takes <paramref name="entry"/>'s call only when its parameter types are exactly this
            /// constructor's: no two constructors of a type share them, so the call is to the very
            /// constructor <see cref="FindBestConstructor"/> chose. Anything else (null included)
            /// leaves the constructor to reflection.
            /// </summary>
            internal void UseGeneratedConstructor(GeneratedConstructorTable.Entry entry)
            {
                bool same = entry != null && entry.ParameterTypes.Length == Parameters.Length;
                for (int i = 0; same && i < Parameters.Length; i++)
                {
                    var parameterType = Parameters[i].ParameterType;
                    // A parameter that can hold Type.Missing stays on reflection: Invoke reads that
                    // value as "use the default" (or refuses it), a typed call would pass it on.
                    // Decided here, once, so the call itself checks no argument.
                    same = entry.ParameterTypes[i] == parameterType && !parameterType.IsAssignableFrom(typeof(System.Reflection.Missing));
                }
                Volatile.Write(ref _generated, same ? entry.Construct : null);
            }

            /// <summary>The constructor call with <paramref name="args"/> (null for none): the generated one when there is one, else reflection's.</summary>
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            internal object Construct(object[] args)
            {
                var generated = Volatile.Read(ref _generated);
                return generated != null ? generated(args ?? Array.Empty<object>()) : Constructor.Invoke(args);
            }

            // Constructions of this type through reflection, in any container, and the compiled
            // constructor call they lead to. Counted per type rather than per container: a
            // container used to compile its own copy of the call at the fourth resolve of a
            // type, so every container built paid an expression compile (tens of microseconds
            // on Mono) for each type it resolved a few times, the same code each time.
            private const int CompileAfter = 4;
            private int _constructions;
            private int _compilations;
            // Func over reference types only: on IL2CPP the expression interpreter instantiates
            // generic code per delegate signature, and a value-type argument there needs AOT
            // code that may not exist.
            private Func<IIndexResolver, ActivatorArgs, object> _activator;

            /// <summary>The compiled constructor call, once this type has been built often enough to earn one; else null.</summary>
            public Func<IIndexResolver, ActivatorArgs, object> Activator
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => Volatile.Read(ref _activator);
            }

            /// <summary>Completed constructions of this type through reflection, in any container (not counted where nothing is compiled).</summary>
            internal int Constructions => Volatile.Read(ref _constructions);
            /// <summary>How many times this type's call was compiled: once at most.</summary>
            internal int Compilations => Volatile.Read(ref _compilations);
            /// <summary>Test switch: compile through the expression path where IL could be emitted.</summary>
            internal static bool ForceExpressionActivatorForTests;

            /// <summary>
            /// Whether this runtime compiles code generated at run time to native code. Without
            /// that (IL2CPP, and any AOT-only runtime) an expression tree is not compiled but
            /// interpreted (System.Linq.Expressions.Interpreter), and an interpreted constructor
            /// call costs several times the ConstructorInfo.Invoke it would replace: measured in
            /// a macOS IL2CPP player, about 1 µs per object against 0.18 µs. Such a runtime keeps
            /// every type on reflection and never pays for the compile either.
            /// </summary>
            internal static readonly bool RuntimeCompilesDynamicCode = DetectCompiledDynamicCode();

            /// <summary>Test switch: behave as a runtime without compiled dynamic code (IL2CPP) does.</summary>
            internal static bool SimulateNoDynamicCodeForTests;

            /// <summary>Whether a type that is built often enough gets a compiled constructor call.</summary>
            internal static bool CompilesCalls
            {
                [MethodImpl(MethodImplOptions.AggressiveInlining)]
                get => RuntimeCompilesDynamicCode && !SimulateNoDynamicCodeForTests;
            }

            private static bool DetectCompiledDynamicCode()
            {
#if ENABLE_IL2CPP
                // IL2CPP reports no dynamic code too; the define also covers a profile that
                // would claim otherwise, since IL2CPP has no JIT to run emitted code on.
                return false;
#else
                // Read at run time, not only by define: a Mono runtime built without a JIT
                // (full AOT, interpreter only) reports here what the define cannot know.
                return RuntimeFeature.IsDynamicCodeSupported && RuntimeFeature.IsDynamicCodeCompiled;
#endif
            }
            /// <summary>Test hook, run inside each compile: lets a test widen the window two compiles could race in.</summary>
            internal static Action CompilingForTests;

            /// <summary>
            /// Counts one completed construction that found no compiled call, and compiles the
            /// call on the <see cref="CompileAfter"/>th: returns it then, null before.
            /// </summary>
            public Func<IIndexResolver, ActivatorArgs, object> CountConstruction()
            {
                // Nothing to earn where nothing is compiled: reflection is the call for good.
                if (!CompilesCalls) return null;
                if (Interlocked.Increment(ref _constructions) < CompileAfter) return null;
                var compiled = Volatile.Read(ref _activator);
                if (compiled != null) return compiled;
                // Once per plan: every container that reaches the threshold while another is
                // compiling waits for that compile instead of making its own copy. Readers of
                // a published call never take the lock.
                lock (this)
                {
                    compiled = _activator;
                    if (compiled == null)
                    {
                        CompilingForTests?.Invoke();
                        compiled = CompileActivator();
                        Interlocked.Increment(ref _compilations);
                        Volatile.Write(ref _activator, compiled);
                    }
                }
                return compiled;
            }

            // (resolver, a) => new T(arg0, ...), arguments as described on ActivatorArgs. The
            // indices are the calling container's, so one compiled call serves every container
            // that builds the type.
            private Func<IIndexResolver, ActivatorArgs, object> CompileActivator()
            {
#if !ENABLE_IL2CPP
                // Where code can be emitted (the Editor, Mono players), the call is written as
                // IL directly. Expression.Compile builds the same method through an expression
                // tree and a lambda compiler: on Mono several times the time and the garbage,
                // and that garbage is collected inside whatever runs next. IL2CPP has no
                // emitter, and a runtime that refuses one falls back to the expression.
                if (!ForceExpressionActivatorForTests)
                {
                    try { return EmitActivator(); }
                    catch (NotSupportedException) { }
                }
#endif
                return CompileActivatorExpression();
            }

#if !ENABLE_IL2CPP
            private Func<IIndexResolver, ActivatorArgs, object> EmitActivator()
            {
                var method = new System.Reflection.Emit.DynamicMethod(
                    "StradaActivator_" + Constructor.DeclaringType.Name, typeof(object),
                    new[] { typeof(IIndexResolver), typeof(ActivatorArgs) }, typeof(Container).Module, skipVisibility: true);
                var il = method.GetILGenerator();
                var index = il.DeclareLocal(typeof(int));
                var argLocals = new System.Reflection.Emit.LocalBuilder[Parameters.Length];
                for (int i = 0; i < argLocals.Length; i++) argLocals[i] = il.DeclareLocal(Parameters[i].ParameterType);
                var result = il.DeclareLocal(typeof(object));
                var indicesField = typeof(ActivatorArgs).GetField(nameof(ActivatorArgs.Indices));
                var offsetField = typeof(ActivatorArgs).GetField(nameof(ActivatorArgs.Offset));
                var constantsField = typeof(ActivatorArgs).GetField(nameof(ActivatorArgs.Constants));
                for (int i = 0; i < Parameters.Length; i++)
                {
                    // index = a.Indices[a.Offset + i]
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldfld, indicesField);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldfld, offsetField);
                    if (i != 0)
                    {
                        il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4, i);
                        il.Emit(System.Reflection.Emit.OpCodes.Add);
                    }
                    il.Emit(System.Reflection.Emit.OpCodes.Ldelem_I4);
                    il.Emit(System.Reflection.Emit.OpCodes.Stloc, index);
                    // index < 0 ? a.Constants[i] : resolver.ResolveByIndex(index)
                    var constant = il.DefineLabel();
                    var done = il.DefineLabel();
                    il.Emit(System.Reflection.Emit.OpCodes.Ldloc, index);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4_0);
                    il.Emit(System.Reflection.Emit.OpCodes.Blt, constant);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldloc, index);
                    il.Emit(System.Reflection.Emit.OpCodes.Callvirt, ResolveByIndexMethod);
                    il.Emit(System.Reflection.Emit.OpCodes.Br, done);
                    il.MarkLabel(constant);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldarg_1);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldfld, constantsField);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldc_I4, i);
                    il.Emit(System.Reflection.Emit.OpCodes.Ldelem_Ref);
                    il.MarkLabel(done);
                    il.Emit(System.Reflection.Emit.OpCodes.Castclass, Parameters[i].ParameterType);
                    il.Emit(System.Reflection.Emit.OpCodes.Stloc, argLocals[i]);
                }
                // The arguments are resolved outside the try, as reflection resolves them
                // before ConstructorInfo.Invoke: only the constructor's own exception is
                // wrapped, in the TargetInvocationException Invoke raises.
                il.BeginExceptionBlock();
                for (int i = 0; i < argLocals.Length; i++) il.Emit(System.Reflection.Emit.OpCodes.Ldloc, argLocals[i]);
                il.Emit(System.Reflection.Emit.OpCodes.Newobj, Constructor);
                if (Constructor.DeclaringType.IsValueType)
                    il.Emit(System.Reflection.Emit.OpCodes.Box, Constructor.DeclaringType);
                il.Emit(System.Reflection.Emit.OpCodes.Stloc, result);
                il.BeginCatchBlock(typeof(Exception));
                il.Emit(System.Reflection.Emit.OpCodes.Newobj, WrapConstructorException);
                il.Emit(System.Reflection.Emit.OpCodes.Throw);
                il.EndExceptionBlock();
                il.Emit(System.Reflection.Emit.OpCodes.Ldloc, result);
                il.Emit(System.Reflection.Emit.OpCodes.Ret);
                return (Func<IIndexResolver, ActivatorArgs, object>)method.CreateDelegate(typeof(Func<IIndexResolver, ActivatorArgs, object>));
            }
#endif

            // new TargetInvocationException(inner): what ConstructorInfo.Invoke throws for a
            // constructor that throws, so a type's exceptions look the same before and after
            // its call is compiled.
            internal static readonly ConstructorInfo WrapConstructorException =
                typeof(TargetInvocationException).GetConstructor(new[] { typeof(Exception) });

            private Func<IIndexResolver, ActivatorArgs, object> CompileActivatorExpression()
            {
                var resolver = Expression.Parameter(typeof(IIndexResolver), "resolver");
                var a = Expression.Parameter(typeof(ActivatorArgs), "a");
                var indices = Expression.Field(a, nameof(ActivatorArgs.Indices));
                var offset = Expression.Field(a, nameof(ActivatorArgs.Offset));
                var constants = Expression.Field(a, nameof(ActivatorArgs.Constants));
                var args = new ParameterExpression[Parameters.Length];
                var body = new Expression[Parameters.Length + 1];
                for (int i = 0; i < args.Length; i++)
                {
                    var type = Parameters[i].ParameterType;
                    var index = Expression.ArrayIndex(indices, i == 0 ? (Expression)offset : Expression.Add(offset, Expression.Constant(i)));
                    args[i] = Expression.Variable(type);
                    body[i] = Expression.Assign(args[i], Expression.Condition(
                        Expression.LessThan(index, Expression.Constant(0)),
                        Expression.Convert(Expression.ArrayIndex(constants, Expression.Constant(i)), type),
                        Expression.Convert(Expression.Call(resolver, ResolveByIndexMethod, index), type)));
                }
                // As on the emitted path: arguments first, then the constructor alone inside
                // the try, its exception wrapped as ConstructorInfo.Invoke wraps it. Converted
                // to object explicitly: Expression.New of a struct is the struct, not a box.
                var thrown = Expression.Parameter(typeof(Exception), "e");
                body[args.Length] = Expression.TryCatch(
                    Expression.Convert(Expression.New(Constructor, args), typeof(object)),
                    Expression.Catch(thrown, Expression.Throw(Expression.New(WrapConstructorException, thrown), typeof(object))));
                return Expression.Lambda<Func<IIndexResolver, ActivatorArgs, object>>(
                    Expression.Block(typeof(object), args, body), resolver, a).Compile();
            }
        }

        internal static ConstructorInfo GetBestConstructor(Type type) => ConstructorPlan.For(type).Constructor;

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> TrackDisposalCache =
            new System.Collections.Concurrent.ConcurrentDictionary<Type, bool>();

        internal static bool TracksTransientDisposal(Type type)
        {
            if (TrackDisposalCache.TryGetValue(type, out var tracks)) return tracks;
            tracks = type.IsDefined(typeof(Strada.Core.DI.Attributes.TrackTransientDisposalAttribute), inherit: true);
            TrackDisposalCache.TryAdd(type, tracks);
            return tracks;
        }

        /// <summary>
        /// The greediest public constructor whose every parameter the container can supply (a
        /// reference type, passed by value); among equally greedy ones, the first declared. With
        /// none suppliable, the greediest, so its unsupplied parameter is what gets reported.
        /// The source generator applies the same rule, so a generated factory and this
        /// container build a type through the same constructor (M08-04). A copy constructor
        /// chosen this way is a cycle, which the build-time check or the first-construction
        /// guard reports.
        /// </summary>
        private static ConstructorInfo FindBestConstructor(Type type)
        {
            var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            if (ctors.Length == 0)
                throw new InvalidOperationException($"No public constructor for {type.Name}");

            if (ctors.Length == 1) return ctors[0];

            ConstructorInfo best = null, greediest = null;
            int bestCount = -1, greediestCount = -1;

            for (int i = 0; i < ctors.Length; i++)
            {
                var parameters = ctors[i].GetParameters();
                if (parameters.Length > greediestCount)
                {
                    greediest = ctors[i];
                    greediestCount = parameters.Length;
                }

                if (parameters.Length <= bestCount) continue;
                bool suppliable = true;
                for (int p = 0; p < parameters.Length && suppliable; p++)
                {
                    var parameterType = parameters[p].ParameterType;
                    suppliable = !parameterType.IsByRef && !parameterType.IsPointer && !parameterType.IsValueType;
                }
                if (suppliable)
                {
                    best = ctors[i];
                    bestCount = parameters.Length;
                }
            }
            return best ?? greediest;
        }

        private static readonly MethodInfo ResolveByIndexMethod =
            typeof(IIndexResolver).GetMethod(nameof(IIndexResolver.ResolveByIndex));

        private static void ClearFactory(Type type)
        {
            var clear = typeof(DirectFactory<>).MakeGenericType(type).GetMethod(nameof(DirectFactory<object>.Clear));
            // Reached only through nameof(), so managed code stripping can remove it.
            if (clear == null)
                throw new InvalidOperationException(
                    $"DirectFactory<{type.Name}>.Clear was stripped by managed code stripping. " +
                    "Add a link.xml entry preserving Strada.Core.DI.DirectFactory`1.");

            clear.Invoke(null, null);
        }

        private static class TypeId<T>
        {
            public static readonly int Id = TypeRegistry.GetId<T>();
        }
    }
}
