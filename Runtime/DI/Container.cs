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
        private readonly Stack<IDisposable> _disposalStack = new Stack<IDisposable>();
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

        internal Container(Dictionary<Type, Registration> registrations, bool autoRegisterSelf = false)
        {
            if (autoRegisterSelf && !registrations.ContainsKey(typeof(IContainer)))
            {
                // Copied: a builder may be built twice, and the second container must not
                // inherit the first one's self registration.
                registrations = new Dictionary<Type, Registration>(registrations);
                registrations[typeof(IContainer)] = Registration.FromInstance(typeof(IContainer), this);
            }

            var count = registrations.Count;
            _registeredTypes = new Type[count];
            _registeredImplementationTypes = new Type[count];
            _factories = new Func<IIndexResolver, object>[count];
            _scopedFactories = new Func<IIndexResolver, object>[count];
            _singletons = new object[count];
            _lifetimes = new Lifetime[count];

            // One array of the registrations in index order, filled by the same pass that
            // assigns the indices: the factory build reads a dependency's registration from
            // it by index instead of hashing its Type again.
            var byIndex = new Registration[count];
            var typeIdMap = BuildTypeIdMap(registrations, byIndex, out _maxTypeId);
            _typeIdToIndex = BuildIndexArray(_maxTypeId, typeIdMap);
            BuildFactories(registrations, typeIdMap, byIndex);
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
        public IContainerScope CreateScope()
        {
            if (_disposed) ThrowDisposed();
            var scopedSlots = Volatile.Read(ref _scopedSlots) ?? BuildScopedSlots();
            var scope = new ContainerScope(this, _factories, _scopedFactories, _lifetimes, _typeIdToIndex, _maxTypeId, _singletons,
                scopedSlots, _scopedCount);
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
                int at = Array.FindIndex(owned, o => ReferenceEquals(o, instance));
                if (at < 0) return false;
                _disposalStack.Clear();
                for (int i = owned.Length - 1; i >= 0; i--)
                    if (i != at) _disposalStack.Push(owned[i]);
                return true;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;

            IDisposable[] pending;
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;

                // Drain the stack into a local snapshot (still LIFO) and run the Dispose calls
                // outside _lock. User Dispose() implementations are arbitrary code; running them
                // under the container-wide lock lets any service that resolves — or that waits on
                // a thread which resolves — deadlock the whole container.
                pending = new IDisposable[_disposalStack.Count];
                for (int i = 0; i < pending.Length; i++)
                    pending[i] = _disposalStack.Pop();
            }

            // Scoped instances go first: they may hold references to the singletons below.
            DisposeOutstandingScopes();

            for (int i = 0; i < pending.Length; i++)
            {
                try
                {
                    pending[i].Dispose();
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

        private Dictionary<int, int> BuildTypeIdMap(Dictionary<Type, Registration> registrations, Registration[] byIndex, out int maxId)
        {
            var map = new Dictionary<int, int>(registrations.Count);
            maxId = 0;
            int index = 0;

            foreach (var kvp in registrations)
            {
                var registration = kvp.Value;
                // Ids start at 1, so 0 means the registration never learned its own id —
                // only the Type-taking overloads, which cannot read TypeId<T>.
                int typeId = registration.TypeId != 0
                    ? registration.TypeId
                    : (registration.TypeId = TypeRegistry.GetId(kvp.Key));
                map[typeId] = index;
                _registeredTypes[index] = kvp.Key;
                byIndex[index] = registration;
                index++;
                if (typeId > maxId) maxId = typeId;
            }
            _registeredCount = index;
            return map;
        }

        private static int[] BuildIndexArray(int maxId, Dictionary<int, int> typeIdMap)
        {
            var arr = new int[maxId + 1];
            for (int i = 0; i <= maxId; i++) arr[i] = -1;
            foreach (var kvp in typeIdMap) arr[kvp.Key] = kvp.Value;
            return arr;
        }

        private void BuildFactories(Dictionary<Type, Registration> registrations, Dictionary<int, int> typeIdMap, Registration[] byIndex)
        {
            // Same enumeration of the same (unmodified) dictionary as BuildTypeIdMap, so the
            // index is the position — no second type-id lookup per registration.
            int position = 0;
            foreach (var kvp in registrations)
            {
                var reg = kvp.Value;
                int index = position++;

                _lifetimes[index] = reg.Lifetime;

                Func<IIndexResolver, object> rawFactory;

                // True when the container itself constructs the instance, and therefore owns
                // its disposal. For a RegisterInstance'd object the caller already handed us a
                // live instance; it is pushed onto the disposal stack once, here, unless the
                // caller registered it as one it keeps ownership of.
                bool containerOwnsInstance = reg.Instance == null;

                if (reg.Instance != null)
                {
                    if (reg.DisposeWithContainer && reg.Instance is IDisposable d)
                    {
                        lock (_lock) _disposalStack.Push(d);
                    }
                    rawFactory = _ => reg.Instance;
                }
                else if (reg.Factory != null)
                {
                    var userFactory = reg.Factory;
                    var serviceType = kvp.Key;
                    rawFactory = resolver =>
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
                else
                {
                    // The generated factory is looked up by the IMPLEMENTATION the user
                    // registered, not by the service key. The generated initializer registers
                    // DirectFactory<Concrete> for every [AutoRegister] class and additionally
                    // DirectFactory<Interface> for its declared interface; keying on the
                    // interface meant Register<IService, ServiceB>() still produced ServiceA
                    // whenever ServiceA's generated factory had claimed IService first, so an
                    // explicit override, an alternative implementation or a test double was
                    // silently ignored wherever the generator ran (DI-06).
                    var implementationType = reg.ImplementationType ?? kvp.Key;
                    _registeredImplementationTypes[index] = implementationType;
                    var directFactory = TryGetDirectFactory(implementationType);
                    rawFactory = directFactory ?? new TieredFactory(reg, registrations, typeIdMap, byIndex).Invoke;

                    if (reg.InjectMembers)
                    {
                        // Neither the generated factory nor the compiled constructor call
                        // touches [Inject] members. The pattern base classes (Controller,
                        // Service) receive their container, World and EventBus through an
                        // [Inject] method, so without this step a controller registered
                        // through a module resolved with every framework property null.
                        var construct = rawFactory;
                        var injectedType = implementationType;
                        // One key per registration, not the Type: two containers that both
                        // register the same type must be able to resolve each other's
                        // instance from inside an injection without being mistaken for a
                        // cycle. The user-factory guard keys on the delegate for the same
                        // reason.
                        var injectionKey = new object();
                        rawFactory = resolver =>
                        {
                            // Build-time cycle detection only sees constructor parameters. An
                            // [Inject] member of the type's own service (or a ring of them)
                            // would re-enter this factory before the singleton is published
                            // and recurse until the stack ran out; the same thread-static
                            // list the user-factory guard uses catches it here.
                            var active = t_activeFactories;
                            if (active == null)
                            {
                                active = new List<object>(4);
                                t_activeFactories = active;
                            }
                            for (int i = 0; i < active.Count; i++)
                            {
                                if (ReferenceEquals(active[i], injectionKey))
                                    ThrowInjectionCycle(injectedType);
                            }

                            active.Add(injectionKey);
                            object instance = null;
                            try
                            {
                                instance = construct(resolver);
                                InjectionProcessor.Inject(instance, resolver as IContainer ?? this);
                                return instance;
                            }
                            catch
                            {
                                // The constructor ran but the object never reached the
                                // caller or the disposal stack: release what it acquired.
                                if (instance is IDisposable half)
                                {
                                    try { half.Dispose(); } catch { /* the original failure is the one to report */ }
                                }
                                throw;
                            }
                            finally
                            {
                                active.RemoveAt(active.Count - 1);
                            }
                        };
                    }
                }

                if (reg.Lifetime == Lifetime.Singleton)
                {
                    _factories[index] = _ =>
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
                                if (containerOwnsInstance && instance is IDisposable owned)
                                    _disposalStack.Push(owned);
                            }
                        }

                        if (dead)
                        {
                            if (containerOwnsInstance && instance is IDisposable late)
                            {
                                try { late.Dispose(); } catch (Exception e) { UnityEngine.Debug.LogException(e); }
                            }
                            ThrowDisposed();
                        }
                        // The loser releases only an object of its own making. For a
                        // RegisterInstance'd service both racers hold the SAME object, and
                        // disposing the "duplicate" disposed the published instance.
                        if (containerOwnsInstance && duplicate is IDisposable d && !ReferenceEquals(duplicate, published))
                            d.Dispose();

                        return published;
                    };
                }
                else if (reg.Lifetime == Lifetime.Scoped)
                {
                    _factories[index] = _ => throw new InvalidOperationException("Cannot resolve scoped type from root container. Use CreateScope() first.");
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

                    if (trackDisposal)
                    {
                        _factories[index] = resolver =>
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
                    else
                    {
                        _factories[index] = rawFactory;
                    }
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowInjectionCycle(Type implementationType) =>
            throw new InvalidOperationException(
                $"Circular dependency detected: '{implementationType.Name}' is resolved again through one of its own " +
                "[Inject] members while it is still being constructed. Member injection cannot depend on the type itself.");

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
        /// A constructor call that starts as reflection and compiles itself after a few uses.
        /// Build() used to compile an expression tree per registration up front (tens of
        /// microseconds each), so a container of a hundred types cost milliseconds before
        /// anything was resolved — and most of those types are resolved once, if at all. The
        /// dependency check still happens here, at build time; only the code generation is
        /// deferred to the types that are actually hot.
        /// </summary>
        private sealed class TieredFactory
        {
            private const int CompileAfter = 4;
            private readonly ConstructorInfo _ctor;
            private readonly int[] _paramIndex;      // -1 where _constants holds the value
            private object[] _constants;     // null until a dependency is a registered instance
            private readonly Type _implType;
            private readonly Dictionary<Type, Registration> _regs;
            private readonly Dictionary<int, int> _typeIdMap;
            private Func<IIndexResolver, object> _compiled;
            private int _calls;

            public TieredFactory(Registration reg, Dictionary<Type, Registration> regs, Dictionary<int, int> typeIdMap, Registration[] byIndex)
            {
                var implType = reg.ImplementationType;
                _implType = implType; _regs = regs; _typeIdMap = typeIdMap;
                var plan = reg.Plan ??= ConstructorPlan.For(implType);
                _ctor = plan.Constructor;
                var parameters = plan.Parameters;
                // A parameterless constructor keeps the shared empty array, and the constants
                // array exists only for a dependency that was registered as an instance â
                // most graphs have none, and this runs once per registration per build.
                _paramIndex = parameters.Length == 0 ? System.Array.Empty<int>() : new int[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                {
                    // By id, not by Type. The plan already holds each parameter's
                    // TypeRegistry id, and this map is keyed by it, so the dependency and its
                    // registration are found with one int-keyed lookup instead of the two
                    // Type-keyed ones (a hash of a RuntimeType costs about 180ns on Mono) a
                    // hundred-type build used to pay per parameter. A value-type parameter
                    // carries id int.MaxValue, which is never a key here, so it still lands
                    // on the same "not registered" message.
                    if (!typeIdMap.TryGetValue(plan.ParameterTypeIds[i], out int depIndex))
                        throw new InvalidOperationException($"Dependency '{parameters[i].ParameterType.Name}' not registered for '{implType.Name}'");
                    var depReg = byIndex[depIndex];
                    if (depReg.Instance != null)
                    {
                        (_constants ??= new object[parameters.Length])[i] = depReg.Instance;
                        _paramIndex[i] = -1;
                    }
                    else _paramIndex[i] = depIndex;
                }
            }

            public object Invoke(IIndexResolver resolver)
            {
                var compiled = Volatile.Read(ref _compiled);
                if (compiled != null) return compiled(resolver);
                if (Interlocked.Increment(ref _calls) >= CompileAfter)
                {
                    compiled = CompileFactory(_implType, _regs, _typeIdMap);
                    Volatile.Write(ref _compiled, compiled);
                    return compiled(resolver);
                }
                if (_paramIndex.Length == 0) return _ctor.Invoke(null);
                var args = new object[_paramIndex.Length];
                for (int i = 0; i < args.Length; i++)
                    args[i] = _paramIndex[i] < 0 ? _constants[i] : resolver.ResolveByIndex(_paramIndex[i]);
                return _ctor.Invoke(args);
            }
        }

        private static Func<IIndexResolver, object> CompileFactory(Type implType, Dictionary<Type, Registration> regs, Dictionary<int, int> typeIdMap)
        {
            var plan = ConstructorPlan.For(implType);
            var ctor = plan.Constructor;
            var parameters = plan.Parameters;
            var resolverParam = Expression.Parameter(typeof(IIndexResolver), "resolver");

            if (parameters.Length == 0)
                return Expression.Lambda<Func<IIndexResolver, object>>(Expression.New(ctor), resolverParam).Compile();

            var args = new Expression[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                var pType = parameters[i].ParameterType;
                if (!regs.TryGetValue(pType, out var depReg))
                    throw new InvalidOperationException($"Dependency '{pType.Name}' not registered for '{implType.Name}'");
                args[i] = BuildDependencyExpr(pType, depReg, typeIdMap, resolverParam);
            }
            return Expression.Lambda<Func<IIndexResolver, object>>(Expression.New(ctor, args), resolverParam).Compile();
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

            private ConstructorPlan(ConstructorInfo constructor, ParameterInfo[] parameters, bool track)
            {
                Constructor = constructor; Parameters = parameters; TrackTransientDisposal = track;
                ParameterTypeIds = new int[parameters.Length];
                for (int i = 0; i < parameters.Length; i++)
                    ParameterTypeIds[i] = TypeRegistry.GetId(parameters[i].ParameterType);
            }

            private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, ConstructorPlan> Cache =
                new System.Collections.Concurrent.ConcurrentDictionary<Type, ConstructorPlan>();

            public static ConstructorPlan For(Type type)
            {
                if (Cache.TryGetValue(type, out var plan)) return plan;
                var ctor = FindBestConstructor(type);
                plan = new ConstructorPlan(ctor, ctor.GetParameters(),
                    type.IsDefined(typeof(Strada.Core.DI.Attributes.TrackTransientDisposalAttribute), inherit: true));
                Cache.TryAdd(type, plan);
                return plan;
            }
        }

        internal static ConstructorInfo GetBestConstructor(Type type) => ConstructorPlan.For(type).Constructor;

        private static readonly System.Collections.Concurrent.ConcurrentDictionary<Type, bool> TrackDisposalCache =
            new System.Collections.Concurrent.ConcurrentDictionary<Type, bool>();

        private static bool TracksTransientDisposal(Type type)
        {
            if (TrackDisposalCache.TryGetValue(type, out var tracks)) return tracks;
            tracks = type.IsDefined(typeof(Strada.Core.DI.Attributes.TrackTransientDisposalAttribute), inherit: true);
            TrackDisposalCache.TryAdd(type, tracks);
            return tracks;
        }

        private static ConstructorInfo FindBestConstructor(Type type)
        {
            var ctors = type.GetConstructors(BindingFlags.Public | BindingFlags.Instance);
            if (ctors.Length == 0)
                throw new InvalidOperationException($"No public constructor for {type.Name}");

            if (ctors.Length == 1) return ctors[0];

            ConstructorInfo best = ctors[0];
            int bestCount = best.GetParameters().Length;

            for (int i = 1; i < ctors.Length; i++)
            {
                int count = ctors[i].GetParameters().Length;
                if (count > bestCount)
                {
                    best = ctors[i];
                    bestCount = count;
                }
            }
            return best;
        }

        private static readonly MethodInfo ResolveByIndexMethod =
            typeof(IIndexResolver).GetMethod(nameof(IIndexResolver.ResolveByIndex));

        private static Expression BuildDependencyExpr(Type serviceType, Registration reg, Dictionary<int, int> typeIdMap, ParameterExpression resolverParam)
        {
            if (reg.Instance != null)
                return Expression.Constant(reg.Instance, serviceType);

            int index = typeIdMap[TypeRegistry.GetId(serviceType)];
            return Expression.Convert(
                Expression.Call(resolverParam, ResolveByIndexMethod, Expression.Constant(index)),
                serviceType);
        }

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
