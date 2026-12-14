using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Strada.Core.DI
{
    public sealed class ContainerScope : IContainerScope, IIndexResolver
    {
        // Written into a scoped slot by Dispose(). A resolve that started before _disposed was set
        // will then lose its publishing CAS instead of storing a live instance into a slot the
        // disposer has already walked past — which used to leak that instance for good.
        private static readonly object DisposedSlot = new object();

        private readonly Container _parent;
        private readonly Func<IIndexResolver, object>[] _factories;
        private readonly Func<IIndexResolver, object>[] _scopedFactories;
        private readonly Lifetime[] _lifetimes;
        private readonly int[] _typeIdToIndex;
        private readonly int _maxTypeId;
        private readonly object[] _parentSingletons;
        // Registration index -> slot in _scopedInstances, -1 for a non-scoped registration.
        // Shared by every scope of the container (built once, by the container).
        private readonly int[] _scopedSlots;
        private readonly int _scopedCount;
        // This scope's own registrations (CreateScope(Action<IScopeBuilder>)), null for an
        // ordinary scope. Looked up only when the container's tables miss, so the common path
        // pays nothing; a scoped local's instance lives in slot _scopedCount + its entry index.
        private readonly ScopeBuilder _locals;
        private readonly int _slotCount;
        // One slot per SCOPED registration (and per scope registration), allocated by the first
        // scoped resolve (under _disposeLock). It used to be object[allRegistrations], allocated
        // by every scope, used or not (M01-12).
        private object[] _scopedInstances;
        private volatile bool _disposed;
        private readonly object _disposeLock = new object();

        // Every disposable this scope owns — scoped instances and [TrackTransientDisposal]
        // transients alike — in the order it acquired them. Dispose walks it backwards, so a
        // dependent (acquired after the dependency it asked for) is released before that
        // dependency. The old walk went by registration index, which is unrelated to who
        // depends on whom, and a dependent's Dispose could find its dependency already gone
        // (DI-04). Allocated on first use.
        private List<IDisposable> _acquired;

        // This scope's tracking slot in the owning container (-1 once released), guarded by
        // the container's lock. The container holds the scope only weakly, through a pooled
        // weak reference in that slot; the index makes the unlink in Dispose O(1).
        internal int TrackingSlot = -1;

        /// <summary>
        /// Raised once, at the start of <see cref="Dispose"/>, before any owned instance is
        /// released. A wrapper that caches instances of its own (AsyncContainerScope) hooks
        /// this so the root container's teardown, which only knows this scope, reaches the
        /// wrapper's instances too.
        /// </summary>
        internal event Action Disposing;

        public IContainer Parent => _parent;

        internal ContainerScope(
            Container parent,
            Func<IIndexResolver, object>[] factories,
            Func<IIndexResolver, object>[] scopedFactories,
            Lifetime[] lifetimes,
            int[] typeIdToIndex,
            int maxTypeId,
            object[] parentSingletons,
            int[] scopedSlots,
            int scopedCount,
            ScopeBuilder locals = null)
        {
            _parent = parent;
            _factories = factories;
            _scopedFactories = scopedFactories;
            _lifetimes = lifetimes;
            _typeIdToIndex = typeIdToIndex;
            _maxTypeId = maxTypeId;
            _parentSingletons = parentSingletons;
            _scopedSlots = scopedSlots;
            _scopedCount = scopedCount;
            _locals = locals;
            _slotCount = scopedCount + (locals?.Count ?? 0);
            if (locals != null)
            {
                // A registered instance is the scope's from the start, so it is released last.
                for (int i = 0; i < locals.Count; i++)
                    if (locals.Entries[i].Instance is IDisposable owned)
                        (_acquired ??= new List<IDisposable>(8)).Add(owned);
            }
        }

        /// <summary>
        /// Takes ownership of a <c>[TrackTransientDisposal]</c> transient created through this scope.
        /// </summary>
        internal void TrackDisposable(IDisposable disposable)
        {
            // The ownership decision is made under the lock; the Dispose — user code — runs
            // outside it, where it cannot deadlock against a resolver waiting for the lock.
            bool dead;
            lock (_disposeLock)
            {
                dead = _disposed;
                if (!dead) (_acquired ??= new List<IDisposable>(8)).Add(disposable);
            }
            if (dead)
            {
                disposable.Dispose();
                throw new ObjectDisposedException(nameof(ContainerScope));
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Resolve<T>() where T : class
        {
            int typeId = TypeRegistry.GetId<T>();
            return (T)ResolveById(typeId, typeof(T));
        }

        public object Resolve(Type type)
        {
            int typeId = TypeRegistry.GetId(type);
            return ResolveById(typeId, type);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private object ResolveById(int typeId, Type requestedType)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ContainerScope));

            if (typeId > _maxTypeId)
                return ResolveMissed(typeId, requestedType);

            int index = _typeIdToIndex[typeId];
            if (index < 0)
                return ResolveMissed(typeId, requestedType);

            return ResolveByIndex(index);
        }

        // Not registered on the container: one of this scope's own registrations, or an error.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private object ResolveMissed(int typeId, Type requestedType)
        {
            int local = _locals?.IndexOf(typeId) ?? -1;
            if (local < 0)
                throw new InvalidOperationException($"Type '{requestedType.FullName}' is not registered in the container");
            return ResolveLocal(local);
        }

        /// <summary>
        /// A constructor dependency of a scope registration: the container's "not registered"
        /// error names the type that needed it, as at the container.
        /// </summary>
        internal object ResolveDependency(int typeId, Type dependency, Type dependent)
        {
            if (!IsRegisteredId(typeId)) throw Container.MissingDependency(dependency, dependent);
            return ResolveById(typeId, dependency);
        }

        private object ResolveLocal(int local)
        {
            ref var entry = ref _locals.Entries[local];
            if (entry.Instance != null) return entry.Instance;

            if (entry.Lifetime == Lifetime.Scoped)
            {
                int slot = _scopedCount + local;
                var slots = Volatile.Read(ref _scopedInstances);
                if (slots != null)
                {
                    var existing = Volatile.Read(ref slots[slot]);
                    if (existing != null)
                    {
                        if (ReferenceEquals(existing, DisposedSlot))
                            throw new ObjectDisposedException(nameof(ContainerScope));
                        return existing;
                    }
                }
                var created = ConstructLocal(local);
                return PublishScoped(slot, created, own: !entry.UserFactory || !_parent.OwnsDisposable(created));
            }

            var instance = ConstructLocal(local);
            if (entry.TrackDisposal && instance is IDisposable disposable && (!entry.UserFactory || !_parent.OwnsDisposable(instance)))
                TrackDisposable(disposable);
            return instance;
        }

        // Scope registrations being constructed on this thread, as (scope, registration) pairs.
        [ThreadStatic] private static List<KeyValuePair<ContainerScope, int>> t_localsUnderConstruction;

        // A scope registration's constructor or factory under a cycle guard: a cycle among them
        // throws instead of exhausting the stack. The guard is per scope and registration, not
        // per type: the same type built in another scope during construction (a constructor
        // that opens a nested scope registering it too) is not a cycle.
        private object ConstructLocal(int local)
        {
            var active = t_localsUnderConstruction ??= new List<KeyValuePair<ContainerScope, int>>(4);
            for (int i = 0; i < active.Count; i++)
                if (ReferenceEquals(active[i].Key, this) && active[i].Value == local)
                    Container.ThrowConstructionCycle(_locals.Entries[local].ServiceType);
            active.Add(new KeyValuePair<ContainerScope, int>(this, local));
            try { return _locals.Entries[local].Factory(this); }
            finally { active.RemoveAt(active.Count - 1); }
        }

        private bool IsRegisteredId(int typeId) =>
            typeId <= _maxTypeId && _typeIdToIndex[typeId] >= 0 || _locals != null && _locals.IndexOf(typeId) >= 0;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        object IIndexResolver.ResolveByIndex(int index) => ResolveByIndex(index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal object ResolveByIndex(int index)
        {
            // Compiled factories reach this directly through IIndexResolver, bypassing the checks
            // in ResolveById, so both guards belong here too.
            if (_disposed)
                throw new ObjectDisposedException(nameof(ContainerScope));
            if ((uint)index >= (uint)_lifetimes.Length)
                throw new ArgumentOutOfRangeException(nameof(index));

            var lifetime = _lifetimes[index];

            if (lifetime == Lifetime.Singleton)
            {
                var existing = Volatile.Read(ref _parentSingletons[index]);
                if (existing != null)
                    return existing;

                return _parent.ResolveByIndex(index);
            }

            if (lifetime == Lifetime.Scoped)
            {
                int slot = _scopedSlots[index];
                var slots = Volatile.Read(ref _scopedInstances);
                if (slots != null)
                {
                    var existing = Volatile.Read(ref slots[slot]);
                    if (existing != null)
                    {
                        if (ReferenceEquals(existing, DisposedSlot))
                            throw new ObjectDisposedException(nameof(ContainerScope));
                        return existing;
                    }
                }

                return PublishScoped(slot, _scopedFactories[index](this));
            }

            return _factories[index](this);
        }

        /// <summary>
        /// Publishes a scoped instance into <paramref name="slot"/>, or hands back the one a
        /// concurrent resolve published first. Shared by the container's scoped registrations and
        /// the scope's own.
        /// </summary>
        /// <param name="own">
        /// False for an object a scope factory returned that the root container already owns (a
        /// root singleton it forwarded to): published, never released by this scope.
        /// </param>
        private object PublishScoped(int slot, object instance, bool own = true)
        {
            // Publish and record as ONE step under the disposer's lock. Publishing first
            // (CAS) and recording afterwards left a window in which another thread could
            // find this instance in its slot, build a consumer of it and record THAT
            // first — so teardown released the dependency before its consumer. It also
            // meant a slot could hold an instance the list did not know about. Creation
            // stays outside the lock: the factory is user code.
            object prev;
            bool dead;
            lock (_disposeLock)
            {
                dead = _disposed;
                if (!dead && _scopedInstances == null)
                    Volatile.Write(ref _scopedInstances, new object[_slotCount]);
                prev = dead ? DisposedSlot : Volatile.Read(ref _scopedInstances[slot]);
                if (!dead && prev == null)
                {
                    Volatile.Write(ref _scopedInstances[slot], instance);
                    if (own && instance is IDisposable owned)
                        (_acquired ??= new List<IDisposable>(8)).Add(owned);
                }
            }

            if (prev != null)
            {
                // Lost to a concurrent resolve, or the scope died while the factory ran:
                // this instance was never published, so it is released here, exactly once —
                // unless it IS the published object (a scoped factory returning a shared
                // instance), which the winner now owns.
                if (own && !ReferenceEquals(instance, prev))
                    (instance as IDisposable)?.Dispose();
                if (ReferenceEquals(prev, DisposedSlot))
                    throw new ObjectDisposedException(nameof(ContainerScope));
                return prev;
            }

            return instance;
        }

        public bool TryResolve<T>(out T instance) where T : class
        {
            if (_disposed)
            {
                instance = null;
                return false;
            }

            int typeId = TypeRegistry.GetId<T>();

            if (typeId > _maxTypeId || _typeIdToIndex[typeId] < 0)
            {
                int local = _locals?.IndexOf(typeId) ?? -1;
                instance = local < 0 ? null : (T)ResolveLocal(local);
                return local >= 0;
            }

            instance = (T)ResolveByIndex(_typeIdToIndex[typeId]);
            return true;
        }

        public IContainerScope CreateScope()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ContainerScope));

            // Child scopes are rooted at the same container, so route through it: that is what
            // registers the new scope for teardown when the container is disposed.
            return _parent.CreateScope();
        }

        /// <summary>
        /// A scope with registrations of its own (see <see cref="IScopeBuilder"/>), rooted at the
        /// container like every scope created from a scope: this scope's registrations are not
        /// inherited.
        /// </summary>
        public IContainerScope CreateScope(Action<IScopeBuilder> configure)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(ContainerScope));
            return _parent.CreateScope(configure);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsRegistered<T>() where T : class
        {
            return IsRegisteredId(TypeRegistry.GetId<T>());
        }

        public bool IsRegistered(Type type)
        {
            return IsRegisteredId(TypeRegistry.GetId(type));
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            List<IDisposable> acquired;
            Action disposing;
            lock (_disposeLock)
            {
                if (_disposed)
                    return;

                _disposed = true;

                disposing = Disposing;
                Disposing = null;

                acquired = _acquired;
                _acquired = null;

                // Every published instance is in _acquired: publish and record are one step
                // under this lock (see ResolveByIndex), so the slots need no second walk for
                // disposables — the HashSet backstop that did it allocated on every Dispose.
                // The sentinel still goes into every slot: a resolve that read a live slot
                // array before _disposed was set must not hand out an instance released below.
                var slots = _scopedInstances;
                if (slots != null)
                {
                    for (int i = 0; i < slots.Length; i++)
                        Volatile.Write(ref slots[i], DisposedSlot);
                }
            }

            // Everything below runs user code — the wrapper's cleanup and every Dispose — and
            // so runs OUTSIDE the lock: a cleanup that waited on a thread blocked in a resolve
            // (which records its acquisition under the same lock) would deadlock.
            if (disposing != null)
            {
                try { disposing(); }
                catch (Exception e) { UnityEngine.Debug.LogException(e); }
            }

            // Newest first, each isolated: one Dispose that throws used to abort the walk,
            // leaking every instance after it, and since _disposed was already set the scope
            // could not be disposed again (DI-04).
            if (acquired != null)
            {
                // An instance owned twice here (registered under two keys, or returned by a
                // factory that forwards to another registration) is released once, at its first
                // acquisition, so whatever was built on it later still goes first.
                Container.DropRepeatOwnership(acquired, newestFirst: false);
                for (int i = acquired.Count - 1; i >= 0; i--)
                    if (acquired[i] != null) DisposeIsolated(acquired[i]);
            }

            _parent.UnregisterScope(this);
        }

        /// <summary>
        /// Registers a handler for <see cref="Disposing"/> unless the scope is already
        /// disposed, atomically: a wrapper created while its inner scope was being torn down
        /// (the root disposed during an async pre-warm) must learn that immediately rather
        /// than subscribe to an event that has already fired.
        /// </summary>
        /// <returns>False when the scope is already disposed; the handler is not registered.</returns>
        internal bool TryAddDisposing(Action handler)
        {
            lock (_disposeLock)
            {
                if (_disposed) return false;
                Disposing += handler;
                return true;
            }
        }

        private static void DisposeIsolated(IDisposable disposable)
        {
            try
            {
                disposable.Dispose();
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);
            }
        }
    }
}
