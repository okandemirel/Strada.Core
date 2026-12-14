using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Strada.Core.DI
{
    public sealed class AsyncContainerScope : IContainerScope, IAsyncDisposable
    {
        private static readonly object Initialized = new object();

        private readonly IContainerScope _innerScope;
        private readonly Func<Type, CancellationToken, ValueTask<object>>[] _asyncFactories;
        private readonly object[] _asyncInstances;
        // The async-factory slots in the order their instances were published, so teardown can
        // release them last-acquired first (M10-15). Sized once; a slot is published at most once.
        private readonly int[] _acquisitionOrder;
        private int _acquiredCount;
        private readonly int[] _typeIdToAsyncIndex;
        private readonly int _maxAsyncTypeId;

        // Deliberately never disposed. An in-flight ResolveAsync can be holding it when the scope is
        // torn down, and Release() on a disposed SemaphoreSlim throws out of that method's finally
        // block, masking whatever the caller was doing. AvailableWaitHandle is never touched, so the
        // semaphore owns no unmanaged resource and the GC can reclaim it.
        private readonly SemaphoreSlim _initLock = new(1, 1);

        // Instances whose InitializeAsync has already completed for this scope. Scoped and Singleton
        // resolves hand back the same cached object every time, so without this every ResolveAsync
        // would re-run initialization. Weak keys: a transient resolved once must not be retained.
        private readonly ConditionalWeakTable<object, object> _initialized = new ConditionalWeakTable<object, object>();

        // 0 = live, 1 = disposed. An int so Dispose/DisposeAsync can claim it with Interlocked and
        // only one of them ever runs the teardown.
        private int _disposed;

        internal AsyncContainerScope(
            IContainerScope innerScope,
            Func<Type, CancellationToken, ValueTask<object>>[] asyncFactories = null,
            int[] typeIdToAsyncIndex = null,
            int maxAsyncTypeId = -1,
            IReadOnlyList<object> preWarmedInstances = null)
        {
            _innerScope = innerScope;
            _asyncFactories = asyncFactories ?? Array.Empty<Func<Type, CancellationToken, ValueTask<object>>>();
            _asyncInstances = new object[_asyncFactories.Length];
            _acquisitionOrder = new int[_asyncFactories.Length];
            _typeIdToAsyncIndex = typeIdToAsyncIndex ?? Array.Empty<int>();
            _maxAsyncTypeId = maxAsyncTypeId;

            if (preWarmedInstances != null)
            {
                for (int i = 0; i < preWarmedInstances.Count; i++)
                {
                    // PreWarm can name the same scoped type twice, which yields the same instance;
                    // ConditionalWeakTable.Add throws on a duplicate key.
                    var instance = preWarmedInstances[i];
                    if (!_initialized.TryGetValue(instance, out _))
                        _initialized.Add(instance, Initialized);
                }
            }

            // The root container tears down the scopes it created, and it only knows the inner
            // scope. Hooking its disposal is how the root's Dispose reaches the instances this
            // wrapper caches from its async factories; without it they outlived the container
            // and kept resolving after it was gone (DI-05).
            // Atomically with the inner scope's own disposed check: if the root was disposed
            // while BuildAsync was still pre-warming, the inner scope is already gone and this
            // wrapper is born disposed instead of subscribing to an event that has fired.
            if (innerScope is ContainerScope inner && !inner.TryAddDisposing(OnInnerScopeDisposing))
                _disposed = 1;
        }

        // Guards the async cache against a result being published after the disposer has
        // walked it: the writer checks disposal and writes under it, the disposer flips the
        // flag and empties the cache under it. Never held across user code.
        private readonly object _publishLock = new object();

        private void OnInnerScopeDisposing()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            DisposeAsyncFactoryInstances();
        }

        private bool IsDisposed => Volatile.Read(ref _disposed) != 0;

        public IContainer Parent => _innerScope.Parent;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Resolve<T>() where T : class => _innerScope.Resolve<T>();

        public object Resolve(Type type) => _innerScope.Resolve(type);

        public bool TryResolve<T>(out T instance) where T : class => _innerScope.TryResolve(out instance);

        public bool IsRegistered<T>() where T : class => _innerScope.IsRegistered<T>();

        public bool IsRegistered(Type type) => _innerScope.IsRegistered(type);

        public IContainerScope CreateScope() => _innerScope.CreateScope();

        /// <summary>The wrapped scope, for <see cref="ScopeBuilderExtensions.CreateScope"/>.</summary>
        internal IContainerScope InnerScope => _innerScope;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public async ValueTask<T> ResolveAsync<T>(CancellationToken cancellation = default) where T : class
        {
            if (IsDisposed)
                throw new ObjectDisposedException(nameof(AsyncContainerScope));

            int typeId = TypeRegistry.GetId<T>();

            if (typeId <= _maxAsyncTypeId && _typeIdToAsyncIndex.Length > typeId)
            {
                int asyncIndex = _typeIdToAsyncIndex[typeId];
                if (asyncIndex >= 0)
                    return (T)await ResolveFromAsyncFactoryAsync(asyncIndex, typeof(T), cancellation).ConfigureAwait(false);
            }

            var instance = _innerScope.Resolve<T>();
            await EnsureInitializedAsync(instance, cancellation).ConfigureAwait(false);
            return instance;
        }

        public async ValueTask<object> ResolveAsync(Type type, CancellationToken cancellation = default)
        {
            if (IsDisposed)
                throw new ObjectDisposedException(nameof(AsyncContainerScope));

            int typeId = TypeRegistry.GetId(type);

            if (typeId <= _maxAsyncTypeId && _typeIdToAsyncIndex.Length > typeId)
            {
                int asyncIndex = _typeIdToAsyncIndex[typeId];
                if (asyncIndex >= 0)
                    return await ResolveFromAsyncFactoryAsync(asyncIndex, type, cancellation).ConfigureAwait(false);
            }

            var instance = _innerScope.Resolve(type);
            await EnsureInitializedAsync(instance, cancellation).ConfigureAwait(false);
            return instance;
        }

        /// <summary>
        /// Resolves an async-factory registration, caching the result for the scope's lifetime.
        /// </summary>
        /// <remarks>
        /// Without the cache an async factory behaves as an untracked transient: every ResolveAsync
        /// builds another instance and nothing ever disposes any of them, even though the factory
        /// was registered on a scope builder.
        /// </remarks>
        private async ValueTask<object> ResolveFromAsyncFactoryAsync(int asyncIndex, Type type, CancellationToken cancellation)
        {
            var cached = Volatile.Read(ref _asyncInstances[asyncIndex]);
            if (cached != null)
                return cached;

            await _initLock.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                cached = _asyncInstances[asyncIndex];
                if (cached == null)
                {
                    var created = await _asyncFactories[asyncIndex](type, cancellation).ConfigureAwait(false);
                    // The scope may have been disposed while the factory was running. Its
                    // teardown has already walked the cache, so a result written now would
                    // never be released; the late result is released here and the caller
                    // learns the scope is gone (DI-05).
                    bool dead;
                    lock (_publishLock)
                    {
                        dead = IsDisposed;
                        if (!dead)
                        {
                            Volatile.Write(ref _asyncInstances[asyncIndex], created);
                            // A null result is not cached, and the factory runs again on the
                            // next resolve: only an instance takes a place in the order.
                            if (created != null) _acquisitionOrder[_acquiredCount++] = asyncIndex;
                        }
                    }
                    if (dead)
                    {
                        Release(created);
                        throw new ObjectDisposedException(nameof(AsyncContainerScope));
                    }
                    cached = created;
                }
            }
            finally
            {
                _initLock.Release();
            }

            return cached;
        }

        private async ValueTask EnsureInitializedAsync(object instance, CancellationToken cancellation)
        {
            if (!(instance is IAsyncInitializable asyncInit))
                return;

            await _initLock.WaitAsync(cancellation).ConfigureAwait(false);
            try
            {
                // The scope may have died while this waited for the lock. The cached-initialized
                // early return used to skip the check below, handing back an object the
                // teardown had already disposed.
                if (IsDisposed)
                    throw new ObjectDisposedException(nameof(AsyncContainerScope));

                if (_initialized.TryGetValue(instance, out _))
                    return;

                await asyncInit.InitializeAsync(cancellation).ConfigureAwait(false);

                // The instance belongs to the inner scope, which disposed it if the scope went
                // away during InitializeAsync; nothing to release here, but the caller must not
                // receive an object that has already been torn down.
                if (IsDisposed)
                    throw new ObjectDisposedException(nameof(AsyncContainerScope));

                // Recorded only after success, so a failed initialization can be retried.
                _initialized.Add(instance, Initialized);
            }
            finally
            {
                _initLock.Release();
            }
        }

        public void Dispose()
        {
            if (!ClaimDisposal(out var instances)) return;

            try
            {
                for (int i = 0; i < instances.Length; i++)
                    Release(instances[i]);
            }
            finally
            {
                _innerScope.Dispose();
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (!ClaimDisposal(out var instances)) return;

            // Each instance isolated, and the inner scope released whatever happened: the
            // first DisposeAsync that threw used to leave every later instance and the inner
            // scope alive, and with the flag already set nothing could try again.
            try
            {
                for (int i = 0; i < instances.Length; i++)
                {
                    var instance = instances[i];
                    if (instance == null) continue;
                    try
                    {
                        if (instance is IAsyncDisposable asyncDisposable)
                            await asyncDisposable.DisposeAsync().ConfigureAwait(false);
                        else
                            (instance as IDisposable)?.Dispose();
                    }
                    catch (Exception e)
                    {
                        UnityEngine.Debug.LogException(e);
                    }
                }
            }
            finally
            {
                if (_innerScope is IAsyncDisposable innerAsync)
                    await innerAsync.DisposeAsync().ConfigureAwait(false);
                else
                    _innerScope.Dispose();
            }
        }

        /// <summary>
        /// Flips the disposed flag and empties the cache in one critical section with the
        /// publisher, so no result can land in the cache after it was drained. Returns false
        /// when another disposer got there first.
        /// </summary>
        private bool ClaimDisposal(out object[] instances)
        {
            lock (_publishLock)
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    instances = Array.Empty<object>();
                    return false;
                }
                instances = TakeInstancesLastAcquiredFirst();
                return true;
            }
        }

        private void DisposeAsyncFactoryInstances()
        {
            object[] instances;
            lock (_publishLock) instances = TakeInstancesLastAcquiredFirst();
            for (int i = 0; i < instances.Length; i++)
                Release(instances[i]);
        }

        /// <summary>
        /// Empties the cache and returns what it held in the reverse of the order it was
        /// acquired: an instance acquired after another may use it while it is released, so it
        /// goes first. Slot order is registration order, which released a connection
        /// registered first before the component that flushes through it (M10-15). Called
        /// under <see cref="_publishLock"/>.
        /// </summary>
        private object[] TakeInstancesLastAcquiredFirst()
        {
            var instances = new object[_acquiredCount];
            for (int i = 0; i < instances.Length; i++)
                instances[i] = Interlocked.Exchange(ref _asyncInstances[_acquisitionOrder[_acquiredCount - 1 - i]], null);
            _acquiredCount = 0;
            return instances;
        }

        /// <summary>
        /// Releases one cached instance on the synchronous path. An instance that is only
        /// IAsyncDisposable used to be skipped entirely here; its DisposeAsync is started and
        /// observed instead, so the release is at least begun and any failure is logged.
        /// </summary>
        private static void Release(object instance)
        {
            if (instance == null) return;
            try
            {
                if (instance is IDisposable disposable)
                {
                    disposable.Dispose();
                }
                else if (instance is IAsyncDisposable asyncDisposable)
                {
                    var pending = asyncDisposable.DisposeAsync();
                    if (!pending.IsCompletedSuccessfully)
                    {
                        pending.AsTask().ContinueWith(
                            t => UnityEngine.Debug.LogException(t.Exception),
                            TaskContinuationOptions.OnlyOnFaulted);
                    }
                }
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogException(e);
            }
        }
    }
}
