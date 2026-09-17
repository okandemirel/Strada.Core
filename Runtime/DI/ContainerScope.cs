using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Strada.Core.Pooling;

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
        private readonly object[] _scopedInstances;
        private volatile bool _disposed;
        private readonly object _disposeLock = new object();

        // Every disposable this scope owns — scoped instances and [TrackTransientDisposal]
        // transients alike — in the order it acquired them. Dispose walks it backwards, so a
        // dependent (acquired after the dependency it asked for) is released before that
        // dependency. The old walk went by registration index, which is unrelated to who
        // depends on whom, and a dependent's Dispose could find its dependency already gone
        // (DI-04). Allocated on first use.
        private List<IDisposable> _acquired;

        // The handle the owning container holds us by, so Dispose() can drop it.
        private WeakReference<ContainerScope> _ownerHandle;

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
            object[] parentSingletons)
        {
            _parent = parent;
            _factories = factories;
            _scopedFactories = scopedFactories;
            _lifetimes = lifetimes;
            _typeIdToIndex = typeIdToIndex;
            _maxTypeId = maxTypeId;
            _parentSingletons = parentSingletons;
            _scopedInstances = new object[factories.Length];
        }

        internal void AttachOwnerHandle(WeakReference<ContainerScope> handle) => _ownerHandle = handle;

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
                throw new InvalidOperationException($"Type '{requestedType.FullName}' is not registered in the container");

            int index = _typeIdToIndex[typeId];
            if (index < 0)
                throw new InvalidOperationException($"Type '{requestedType.FullName}' is not registered in the container");

            return ResolveByIndex(index);
        }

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
                var existing = Volatile.Read(ref _scopedInstances[index]);
                if (existing != null)
                {
                    if (ReferenceEquals(existing, DisposedSlot))
                        throw new ObjectDisposedException(nameof(ContainerScope));
                    return existing;
                }

                var instance = _scopedFactories[index](this);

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
                    prev = dead ? DisposedSlot : Volatile.Read(ref _scopedInstances[index]);
                    if (!dead && prev == null)
                    {
                        Volatile.Write(ref _scopedInstances[index], instance);
                        if (instance is IDisposable owned)
                            (_acquired ??= new List<IDisposable>(8)).Add(owned);
                    }
                }

                if (prev != null)
                {
                    // Lost to a concurrent resolve, or the scope died while the factory ran:
                    // this instance was never published, so it is released here, exactly once —
                    // unless it IS the published object (a scoped factory returning a shared
                    // instance), which the winner now owns.
                    if (!ReferenceEquals(instance, prev))
                        (instance as IDisposable)?.Dispose();
                    if (ReferenceEquals(prev, DisposedSlot))
                        throw new ObjectDisposedException(nameof(ContainerScope));
                    return prev;
                }

                return instance;
            }

            return _factories[index](this);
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
                instance = null;
                return false;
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

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool IsRegistered<T>() where T : class
        {
            int typeId = TypeRegistry.GetId<T>();
            return typeId <= _maxTypeId && _typeIdToIndex[typeId] >= 0;
        }

        public bool IsRegistered(Type type)
        {
            int typeId = TypeRegistry.GetId(type);
            return typeId <= _maxTypeId && _typeIdToIndex[typeId] >= 0;
        }

        public void Dispose()
        {
            if (_disposed)
                return;

            List<IDisposable> acquired;
            Action disposing;
            var unlisted = new List<IDisposable>(0);
            lock (_disposeLock)
            {
                if (_disposed)
                    return;

                _disposed = true;

                disposing = Disposing;
                Disposing = null;

                acquired = _acquired;
                _acquired = null;

                // Membership by reference: a value-equality override on a service must not
                // make one instance stand in for another here.
                var listed = acquired == null
                    ? null
                    : new HashSet<IDisposable>(acquired, ReferenceEqualityComparer<IDisposable>.Instance);

                for (int i = 0; i < _scopedInstances.Length; i++)
                {
                    // Swap in the sentinel rather than null: a concurrent resolve that already
                    // passed the _disposed check must fail its CAS on a slot we have walked past.
                    var instance = Interlocked.Exchange(ref _scopedInstances[i], DisposedSlot);
                    // Publish and record happen together under this lock, so a slot instance
                    // missing from the list cannot occur any more; kept as a backstop so a
                    // future change to the publish path cannot turn into a leak.
                    if (instance is IDisposable d && !ReferenceEquals(instance, DisposedSlot)
                        && (listed == null || !listed.Contains(d)))
                        unlisted.Add(d);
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
                for (int i = acquired.Count - 1; i >= 0; i--)
                    DisposeIsolated(acquired[i]);
            }
            for (int i = 0; i < unlisted.Count; i++)
                DisposeIsolated(unlisted[i]);

            _parent.UnregisterScope(_ownerHandle);
            _ownerHandle = null;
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
