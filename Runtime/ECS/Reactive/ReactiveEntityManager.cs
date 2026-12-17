using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.ECS.Core;

namespace Strada.Core.ECS.Reactive
{
    public sealed class ReactiveEntityManager : IDisposable
    {
        private readonly EntityManager _entityManager;
        private readonly bool _ownsEntityManager;
        private readonly Dictionary<Type, object> _reactiveStorages = new(16);
        // The same storages as a list, so a destroy can walk them by index while an OnRemove
        // callback registers a new storage: enumerating the dictionary's Values threw on that
        // mutation and left the entity alive with only some of its components gone (ECS-03).
        private readonly List<IReactiveStorage> _storageList = new(16);

        public EntityManager Entities => _entityManager;

        public ReactiveEntityManager()
        {
            _entityManager = new EntityManager();
            _ownsEntityManager = true;
            Attach();
        }

        /// <summary>
        /// Every path that destroys or clears entities goes through the EntityManager — this
        /// wrapper, the World, a command buffer, a direct call — so that is where the reactive
        /// storages learn about it. They used to be cleaned only by this wrapper's own
        /// DestroyEntity; any other path left the reactive components behind, keyed by index,
        /// for the next entity issued that index to inherit (ECS-02).
        /// </summary>
        private void Attach()
        {
            _entityManager.EntityDestroying += OnEntityDestroying;
            _entityManager.Clearing += OnClearing;
        }

        // How many removal passes a destroy makes before giving up on an OnRemove callback
        // that re-adds a component every time it is removed.
        private const int MaxDestroyPasses = 8;

        private void OnEntityDestroying(Entity entity)
        {
            // An OnRemove callback can add a component back — to a storage this walk already
            // passed, or to a storage it creates — and a single pass by index left it behind
            // for the next entity issued this index. Walk again until a pass removes nothing.
            for (int pass = 0; pass < MaxDestroyPasses; pass++)
            {
                bool removedAny = false;
                for (int i = 0; i < _storageList.Count; i++)
                    removedAny |= _storageList[i].Remove(entity.Index);
                if (!removedAny)
                    return;
            }

            // A callback that re-adds on every pass would otherwise leave its component on a
            // recycled index for the next entity to inherit. The entity is being destroyed;
            // the component goes, without a notification the callback would only answer again.
            UnityEngine.Debug.LogError(
                $"[ReactiveEntityManager] An OnRemove callback keeps re-adding a component to entity {entity.Index} while it is being destroyed; removed without notification after {MaxDestroyPasses} passes.");
            for (int i = 0; i < _storageList.Count; i++)
                _storageList[i].RemoveWithoutNotify(entity.Index);
        }

        private void OnClearing()
        {
            // Clear notifies, and a callback may add components back; repeat until a pass
            // finds every storage empty, then drop whatever a stubborn callback left, silently.
            for (int pass = 0; pass < MaxDestroyPasses; pass++)
            {
                bool any = false;
                for (int i = 0; i < _storageList.Count; i++)
                {
                    if (_storageList[i].Count == 0) continue;
                    any = true;
                    _storageList[i].Clear();
                }
                if (!any) return;
            }
            UnityEngine.Debug.LogError($"[ReactiveEntityManager] An OnRemove callback keeps re-adding components during Clear; cleared without notification after {MaxDestroyPasses} passes.");
            for (int i = 0; i < _storageList.Count; i++)
                _storageList[i].ClearWithoutNotify();
        }

        /// <summary>
        /// Wraps an EntityManager owned by the caller. Disposing this instance releases the
        /// reactive storages only — the injected EntityManager is left alone.
        /// </summary>
        /// <remarks>
        /// Dispose used to tear down the EntityManager unconditionally, which for an injected one
        /// freed the persistent NativeArrays and the whole ComponentStore out from under whoever
        /// actually owned it.
        /// </remarks>
        public ReactiveEntityManager(EntityManager entityManager)
        {
            _entityManager = entityManager ?? throw new ArgumentNullException(nameof(entityManager));
            _ownsEntityManager = false;
            Attach();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ReactiveComponentStorage<T> GetReactiveStorage<T>() where T : unmanaged, IComponent
        {
            var type = typeof(T);
            if (_reactiveStorages.TryGetValue(type, out var storage))
                return (ReactiveComponentStorage<T>)storage;

            // After Dispose the destroy and clear hooks are detached, so a storage made now
            // would never be cleaned (M02-56).
            if (_disposed) throw new ObjectDisposedException(nameof(ReactiveEntityManager));

            var newStorage = new ReactiveComponentStorage<T>();
            _reactiveStorages[type] = newStorage;
            _storageList.Add(newStorage);
            return newStorage;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity() => _entityManager.CreateEntity();

        /// <summary>
        /// Destroys the entity. The reactive components are removed (with their OnRemove
        /// notifications) by the EntityManager's destroy hook, so this is the same operation
        /// whichever path destroys the entity; a stale handle is rejected by the manager.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DestroyEntity(Entity entity) => _entityManager.DestroyEntity(entity);

        // Each of these used to take entity.Index and ignore entity.Version, so a stale handle
        // read or wrote the reactive components of whichever entity had since been given that
        // recycled index. The guards mirror the EntityManager counterparts exactly: Add and Set
        // are no-ops for a dead handle, Remove reports that it removed nothing, Get throws.

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddReactiveComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            if (!_entityManager.Exists(entity))
                return;

            var storage = GetReactiveStorage<T>();
            storage.Add(entity.Index, component);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetReactiveComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            if (!_entityManager.Exists(entity))
                return;

            var storage = GetReactiveStorage<T>();
            storage.Set(entity.Index, component);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool RemoveReactiveComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!_entityManager.Exists(entity))
                return false;

            var storage = GetReactiveStorage<T>();
            return storage.Remove(entity.Index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetReactiveComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!_entityManager.Exists(entity))
                throw new InvalidOperationException(
                    $"Entity {entity.Index}:{entity.Version} does not exist or version mismatch");

            var storage = GetReactiveStorage<T>();
            return storage.Get(entity.Index);
        }

        /// <summary>
        /// Subscribes to additions of <typeparamref name="T"/> and returns a token that removes
        /// exactly this subscription.
        /// </summary>
        /// <remarks>
        /// These three used to return void, and the class exposed no unsubscribe at all: the only
        /// way out was to reach through <see cref="GetReactiveStorage{T}"/> holding the original
        /// delegate instance. A subscriber that outlived nothing therefore kept its whole object
        /// graph alive and kept receiving writes after its target was destroyed. Enrol the token
        /// in a BindingScope or a system's disposables.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SubscriptionToken OnAdd<T>(Action<int, T> callback) where T : unmanaged, IComponent
        {
            return GetReactiveStorage<T>().SubscribeOnAdd(callback);
        }

        /// <inheritdoc cref="OnAdd{T}"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SubscriptionToken OnRemove<T>(Action<int, T> callback) where T : unmanaged, IComponent
        {
            return GetReactiveStorage<T>().SubscribeOnRemove(callback);
        }

        /// <inheritdoc cref="OnAdd{T}"/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public SubscriptionToken OnChange<T>(Action<int, T, T> callback) where T : unmanaged, IComponent
        {
            return GetReactiveStorage<T>().SubscribeOnChange(callback);
        }

        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _entityManager.EntityDestroying -= OnEntityDestroying;
            _entityManager.Clearing -= OnClearing;

            foreach (var storage in _reactiveStorages.Values)
            {
                if (storage is IDisposable d)
                    d.Dispose();
            }
            _reactiveStorages.Clear();
            _storageList.Clear();

            if (_ownsEntityManager)
                _entityManager.Dispose();
        }
    }
}
