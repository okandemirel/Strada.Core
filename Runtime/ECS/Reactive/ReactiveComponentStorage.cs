using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.ECS.Storage;
using UnityEngine;

namespace Strada.Core.ECS.Reactive
{
    internal interface IReactiveStorage
    {
        bool Remove(int entityIndex);
        /// <summary>Removes every component, notifying OnRemove for each.</summary>
        void Clear();
        /// <summary>Removes without OnRemove: the last resort against a callback that keeps re-adding.</summary>
        bool RemoveWithoutNotify(int entityIndex);
        /// <summary>Clears without OnRemove, for the same reason.</summary>
        void ClearWithoutNotify();
        int Count { get; }
    }

    public sealed class ReactiveComponentStorage<T> : IDisposable, IReactiveStorage where T : unmanaged, IComponent
    {
        private const int MaxNotifyDepth = 8;

        private readonly ComponentStorage<T> _storage;
        // Copy-on-write arrays, replaced on subscribe/unsubscribe and read as-is by the
        // notifications. The lists they replace were copied with ToArray() on EVERY
        // notification, so each add, remove or change of a reactive component allocated
        // (QA-02, caught by AllocationRegressionTests).
        // Each subscription is its own entry, so a token removes exactly the subscription it
        // was issued for even when the same delegate was subscribed twice (A, B, A: disposing
        // the first token leaves B, A — the order List.Remove kept, which a search from the
        // end had reversed).
        private Entry<Action<int, T>>[] _onAddCallbacks = Array.Empty<Entry<Action<int, T>>>();
        private Entry<Action<int, T>>[] _onRemoveCallbacks = Array.Empty<Entry<Action<int, T>>>();
        private Entry<Action<int, T, T>>[] _onChangeCallbacks = Array.Empty<Entry<Action<int, T, T>>>();

        private sealed class Entry<TCallback> where TCallback : Delegate
        {
            public readonly TCallback Callback;
            public Entry(TCallback callback) => Callback = callback;
        }
        private int _notifyDepth;

        public ComponentStorage<T> Storage => _storage;
        public int Count => _storage.Count;

        public ReactiveComponentStorage(int sparseCapacity = 1024, int denseCapacity = 256)
        {
            _storage = new ComponentStorage<T>(sparseCapacity, denseCapacity);
        }

        /// <summary>
        /// Subscribes to component additions and returns a token that removes exactly this
        /// subscription.
        /// </summary>
        /// <remarks>
        /// The <c>Unsubscribe*</c> overloads compare delegates by <c>Target</c> reference, so a
        /// lambda that captures anything can only be removed by handing back the very same
        /// delegate instance — which callers writing <c>SubscribeOnAdd((e, c) =&gt; ...)</c> do not
        /// have. The token closes over the list and the delegate, so it works for any callback,
        /// and can be enrolled in a BindingScope or a SystemBase's disposables.
        /// </remarks>
        public SubscriptionToken SubscribeOnAdd(Action<int, T> callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var entry = new Entry<Action<int, T>>(callback);
            _onAddCallbacks = Sync.ReactiveHandlers.Append(_onAddCallbacks, entry);
            return new SubscriptionToken(() => _onAddCallbacks = Sync.ReactiveHandlers.Remove(_onAddCallbacks, entry));
        }

        /// <inheritdoc cref="SubscribeOnAdd"/>
        public SubscriptionToken SubscribeOnRemove(Action<int, T> callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var entry = new Entry<Action<int, T>>(callback);
            _onRemoveCallbacks = Sync.ReactiveHandlers.Append(_onRemoveCallbacks, entry);
            return new SubscriptionToken(() => _onRemoveCallbacks = Sync.ReactiveHandlers.Remove(_onRemoveCallbacks, entry));
        }

        /// <inheritdoc cref="SubscribeOnAdd"/>
        public SubscriptionToken SubscribeOnChange(Action<int, T, T> callback)
        {
            if (callback == null) throw new ArgumentNullException(nameof(callback));
            var entry = new Entry<Action<int, T, T>>(callback);
            _onChangeCallbacks = Sync.ReactiveHandlers.Append(_onChangeCallbacks, entry);
            return new SubscriptionToken(() => _onChangeCallbacks = Sync.ReactiveHandlers.Remove(_onChangeCallbacks, entry));
        }

        /// <summary>
        /// Removes a subscription by delegate identity. Prefer disposing the
        /// <see cref="SubscriptionToken"/> returned by <see cref="SubscribeOnAdd"/>: this overload
        /// only works when the caller still holds the exact delegate instance it subscribed with.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UnsubscribeOnAdd(Action<int, T> callback) => _onAddCallbacks = RemoveEqual(_onAddCallbacks, callback);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UnsubscribeOnRemove(Action<int, T> callback) => _onRemoveCallbacks = RemoveEqual(_onRemoveCallbacks, callback);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void UnsubscribeOnChange(Action<int, T, T> callback) => _onChangeCallbacks = RemoveEqual(_onChangeCallbacks, callback);

        // Delegate EQUALITY, not reference identity: a caller unsubscribing a method group
        // (`Unsubscribe(OnAdd)`) hands over a fresh delegate instance every time, equal to the
        // subscribed one but not the same object. The tokens hold the exact instance, so
        // they work either way.
        private static Entry<TCallback>[] RemoveEqual<TCallback>(Entry<TCallback>[] current, TCallback callback) where TCallback : Delegate
        {
            if (callback == null) return current;
            for (int i = 0; i < current.Length; i++)
            {
                if (!callback.Equals(current[i].Callback)) continue;
                if (current.Length == 1) return Array.Empty<Entry<TCallback>>();
                var shrunk = new Entry<TCallback>[current.Length - 1];
                Array.Copy(current, 0, shrunk, 0, i);
                Array.Copy(current, i + 1, shrunk, i, current.Length - i - 1);
                return shrunk;
            }
            return current;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(int entityIndex, T component)
        {
            // SparseSet.Add silently overwrites when the entity already has the component, so an
            // Add on an existing entity is a value mutation. It used to commit that write with no
            // notification at all — OnAdd correctly suppressed, OnChange never reached — leaving
            // subscribers holding a stale value. Every write now raises exactly one event.
            if (_storage.Contains(entityIndex))
            {
                var previous = _storage.Get(entityIndex);
                _storage.Set(entityIndex, component);
                NotifyChange(entityIndex, previous, component);
                return;
            }

            _storage.Add(entityIndex, component);
            NotifyAdd(entityIndex, component);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Remove(int entityIndex)
        {
            if (!_storage.Contains(entityIndex))
                return false;

            // Mutate first, then notify — the order Add and Set already use. Notifying first left
            // the component still present during the callback, so Contains reported true inside
            // an OnRemove handler and a handler that removed again re-entered, producing up to
            // MaxNotifyDepth duplicate notifications plus an error log. The returned bool was
            // also whatever the second removal decided.
            var component = _storage.Get(entityIndex);
            if (!_storage.Remove(entityIndex))
                return false;

            NotifyRemove(entityIndex, component);
            return true;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Set(int entityIndex, T component)
        {
            if (!_storage.Contains(entityIndex))
            {
                Add(entityIndex, component);
                return;
            }

            var oldValue = _storage.Get(entityIndex);
            _storage.Set(entityIndex, component);
            NotifyChange(entityIndex, oldValue, component);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T Get(int entityIndex) => _storage.Get(entityIndex);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool TryGet(int entityIndex, out T component) => _storage.TryGet(entityIndex, out component);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Contains(int entityIndex) => _storage.Contains(entityIndex);

        private void NotifyAdd(int entityIndex, T component)
        {
            if (_notifyDepth >= MaxNotifyDepth)
            {
                Debug.LogError($"[ReactiveComponentStorage<{typeof(T).Name}>] Max notify depth ({MaxNotifyDepth}) exceeded in OnAdd. Aborting to prevent stack overflow.");
                return;
            }

            _notifyDepth++;
            try
            {
                var snapshot = _onAddCallbacks;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i].Callback(entityIndex, component); }
                    catch (Exception ex) { Debug.LogError($"[ReactiveComponentStorage<{typeof(T).Name}>] Exception in OnAdd callback: {ex}"); }
                }
            }
            finally { _notifyDepth--; }
        }

        private void NotifyRemove(int entityIndex, T component)
        {
            if (_notifyDepth >= MaxNotifyDepth)
            {
                Debug.LogError($"[ReactiveComponentStorage<{typeof(T).Name}>] Max notify depth ({MaxNotifyDepth}) exceeded in OnRemove. Aborting to prevent stack overflow.");
                return;
            }

            _notifyDepth++;
            try
            {
                var snapshot = _onRemoveCallbacks;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i].Callback(entityIndex, component); }
                    catch (Exception ex) { Debug.LogError($"[ReactiveComponentStorage<{typeof(T).Name}>] Exception in OnRemove callback: {ex}"); }
                }
            }
            finally { _notifyDepth--; }
        }

        private void NotifyChange(int entityIndex, T oldValue, T newValue)
        {
            if (_notifyDepth >= MaxNotifyDepth)
            {
                Debug.LogError($"[ReactiveComponentStorage<{typeof(T).Name}>] Max notify depth ({MaxNotifyDepth}) exceeded in OnChange. Aborting to prevent stack overflow.");
                return;
            }

            _notifyDepth++;
            try
            {
                var snapshot = _onChangeCallbacks;
                for (int i = 0; i < snapshot.Length; i++)
                {
                    try { snapshot[i].Callback(entityIndex, oldValue, newValue); }
                    catch (Exception ex) { Debug.LogError($"[ReactiveComponentStorage<{typeof(T).Name}>] Exception in OnChange callback: {ex}"); }
                }
            }
            finally { _notifyDepth--; }
        }

        /// <inheritdoc/>
        public bool RemoveWithoutNotify(int entityIndex) => _storage.Remove(entityIndex);

        /// <inheritdoc/>
        public void ClearWithoutNotify() => _storage.Clear();

        /// <summary>
        /// Removes every component, raising OnRemove for each one.
        /// </summary>
        /// <remarks>
        /// Clear used to forward straight to the sparse set, invalidating every subscriber's view
        /// of the world without telling any of them. The values are read out before the storage is
        /// wiped so the callbacks see the post-state — Contains is already false inside the
        /// handler, matching Remove.
        /// </remarks>
        public void Clear()
        {
            if (_onRemoveCallbacks.Length == 0)
            {
                _storage.Clear();
                return;
            }

            var indices = new List<int>(_storage.Count);
            _storage.GetEntityIndices(indices);

            int count = indices.Count;
            var values = new T[count];
            for (int i = 0; i < count; i++)
                values[i] = _storage.Get(indices[i]);

            _storage.Clear();

            for (int i = 0; i < count; i++)
                NotifyRemove(indices[i], values[i]);
        }

        /// <summary>
        /// Releases the storage and drops every subscription.
        /// </summary>
        /// <remarks>
        /// Deliberately silent, unlike <see cref="Clear"/>: the callbacks are dropped before the
        /// native memory is released, because a handler invoked during teardown would be handed a
        /// storage it can no longer read.
        /// </remarks>
        public void Dispose()
        {
            _onAddCallbacks = Array.Empty<Entry<Action<int, T>>>();
            _onRemoveCallbacks = Array.Empty<Entry<Action<int, T>>>();
            _onChangeCallbacks = Array.Empty<Entry<Action<int, T, T>>>();
            _storage.Dispose();
        }
    }
}
