using System;
using Strada.Core.Communication;
using Strada.Core.Core;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.World;
using Strada.Core.Patterns.Interfaces;

namespace Strada.Core.Sync
{
    public class ECSAdapter : IService, ILoopRunner, IDisposable
    {
        private World _world;
        private bool _autoUpdate = true;
        private bool _registeredWithLoop;

        public World World => _world;
        public EntityManager EntityManager => _world?.EntityManager;
        public EventBus EventBus => _world?.EventBus;
        public bool AutoUpdate { get => _autoUpdate; set => _autoUpdate = value; }

        /// <summary>
        /// When true, this adapter's own <see cref="CreateEntity"/>, <see cref="DestroyEntity"/>,
        /// <see cref="AddComponent{T}"/>, <see cref="SetComponent{T}"/> and
        /// <see cref="RemoveComponent{T}"/> publish <see cref="EntityCreated"/>,
        /// <see cref="EntityDestroyed"/>, <see cref="ComponentAdded{T}"/>,
        /// <see cref="ComponentChanged{T}"/> and <see cref="ComponentRemoved{T}"/> on the World's
        /// EventBus, carrying the live entity handle that
        /// <c>EntityMediator.OnComponentChanged</c> matches on. Off by default: nothing in Core
        /// published these events before (M10-13), and code that publishes them itself must not
        /// receive each one twice. Writes made directly through the EntityManager, a system, a
        /// job or a command buffer publish nothing either way.
        /// </summary>
        public bool PublishSyncEvents { get; set; }

        public ECSAdapter() { }

        public ECSAdapter(World world)
        {
            _world = world;
        }

        public void SetWorld(World world)
        {
            _world?.Dispose();
            _world = world;
        }

        public void Initialize()
        {
            _world?.Initialize();
            RegisterWithPlayerLoop();
        }

        public void RegisterWithPlayerLoop()
        {
            if (_registeredWithLoop) return;
            _registeredWithLoop = true;

            PlayerLoop.RegisterUpdate(OnUpdate);
            PlayerLoop.RegisterLateUpdate(OnLateUpdate);
            PlayerLoop.RegisterFixedUpdate(OnFixedUpdate);
        }

        public void UnregisterFromPlayerLoop()
        {
            if (!_registeredWithLoop) return;
            _registeredWithLoop = false;

            PlayerLoop.UnregisterUpdate(OnUpdate);
            PlayerLoop.UnregisterLateUpdate(OnLateUpdate);
            PlayerLoop.UnregisterFixedUpdate(OnFixedUpdate);
        }

        public void Update(float deltaTime) => OnUpdate(deltaTime);
        public void LateUpdate(float deltaTime) => OnLateUpdate(deltaTime);
        public void FixedUpdate(float fixedDeltaTime) => OnFixedUpdate(fixedDeltaTime);

        public void OnUpdate(float deltaTime)
        {
            if (_autoUpdate)
                _world?.Update(deltaTime);
        }

        public void OnLateUpdate(float deltaTime)
        {
            if (_autoUpdate)
                _world?.LateUpdate(deltaTime);
        }

        public void OnFixedUpdate(float fixedDeltaTime)
        {
            if (_autoUpdate)
                _world?.FixedUpdate(fixedDeltaTime);
        }

        public Entity CreateEntity()
        {
            var entity = _world.CreateEntity();
            if (PublishSyncEvents)
                _world.EventBus?.Publish(new EntityCreated(entity));
            return entity;
        }

        public void DestroyEntity(Entity entity)
        {
            if (!PublishSyncEvents)
            {
                _world.DestroyEntity(entity);
                return;
            }

            var entities = _world.EntityManager;
            bool existed = entities.Exists(entity);
            _world.DestroyEntity(entity);
            if (existed && !entities.Exists(entity))
                _world.EventBus?.Publish(new EntityDestroyed(entity));
        }

        public void AddComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            var entities = _world.EntityManager;
            if (!PublishSyncEvents || !entities.Exists(entity))
            {
                _world.AddComponent(entity, component);
                return;
            }

            // Adding a component the entity already has overwrites it: that is a change.
            bool had = entities.HasComponent<T>(entity);
            var old = had ? entities.GetComponent<T>(entity) : default;
            _world.AddComponent(entity, component);
            if (had) _world.EventBus?.Publish(new ComponentChanged<T>(entity, old, component));
            else _world.EventBus?.Publish(new ComponentAdded<T>(entity, component));
        }

        public T GetComponent<T>(Entity entity) where T : unmanaged, IComponent
            => _world.GetComponent<T>(entity);

        public void SetComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            if (!PublishSyncEvents || !_world.EntityManager.Exists(entity))
            {
                _world.SetComponent(entity, component);
                return;
            }

            // For a live entity, GetComponent throws for a missing component exactly as
            // SetComponent does.
            var old = _world.GetComponent<T>(entity);
            _world.SetComponent(entity, component);
            _world.EventBus?.Publish(new ComponentChanged<T>(entity, old, component));
        }

        public void RemoveComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            var entities = _world.EntityManager;
            if (!PublishSyncEvents || !entities.Exists(entity) || !entities.HasComponent<T>(entity))
            {
                _world.RemoveComponent<T>(entity);
                return;
            }

            var old = entities.GetComponent<T>(entity);
            _world.RemoveComponent<T>(entity);
            _world.EventBus?.Publish(new ComponentRemoved<T>(entity, old));
        }

        public bool HasComponent<T>(Entity entity) where T : unmanaged, IComponent
            => _world.HasComponent<T>(entity);

        public void Dispose()
        {
            UnregisterFromPlayerLoop();
            _world?.Dispose();
            _world = null;
        }
    }
}
