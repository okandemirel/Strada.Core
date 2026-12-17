using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.ECS.Core;

namespace Strada.Core.ECS.Archetypes
{
    public sealed class ArchetypeManager : IDisposable
    {
        /// <summary>
        /// Below this many pending destructions a sweep is not worth walking every list.
        /// </summary>
        private const int MinSweepBatch = 64;

        private readonly EntityManager _entities;
        private readonly Dictionary<Type, IEntityDescriptor> _descriptors = new(32);
        private readonly Dictionary<Type, Tracked> _entitiesByArchetype = new(32);

        /// <summary>
        /// One archetype's tracking list and the snapshot <see cref="GetEntities{T}()"/> hands out.
        /// </summary>
        /// <remarks>
        /// GetEntities used to return the list itself, and the lazy sweep run by
        /// DestroyEntity&lt;T&gt; (and by any count read from a destroy callback) compacts it in
        /// place: a caller destroying "every enemy" by index stopped halfway, and a foreach threw
        /// (M02-02). The snapshot is a separate array that is never written once handed out; it is
        /// rebuilt on the first read after the list changes, so reading it every frame allocates
        /// only when the archetype's membership changed. GetEntities&lt;T&gt;(List) copies without
        /// allocating at all.
        /// </remarks>
        private sealed class Tracked
        {
            public readonly List<Entity> Entities = new(256);
            public Entity[] Snapshot;

            public Entity[] GetSnapshot()
                => Snapshot ??= Entities.Count == 0 ? Array.Empty<Entity>() : Entities.ToArray();

            public void Add(Entity entity)
            {
                Entities.Add(entity);
                Snapshot = null;
            }
        }

        // The tracking lists are a cache of entity handles, not the source of truth: an entity
        // created here can be destroyed through EntityManager.DestroyEntity or World.DestroyEntity,
        // neither of which knows this class exists. These two fields let a sweep that drops the
        // dead handles be scheduled lazily, so the common path stays O(1). Comparing the
        // EntityManager's destroy counter against the last swept value tells us in one integer
        // compare whether anything can have died since the lists were last validated.
        private int _lastSweptDestroyVersion;
        private int _trackedCount;

        private bool _disposed;

        public ArchetypeManager(EntityManager entities)
        {
            _entities = entities ?? throw new ArgumentNullException(nameof(entities));
            _lastSweptDestroyVersion = entities.DestroyVersion;
        }

        public void RegisterDescriptor<T>() where T : IEntityDescriptor, new()
        {
            _descriptors[typeof(T)] = new T();
            EnsureTrackingList(typeof(T));
        }

        public void RegisterDescriptor<T>(T descriptor) where T : IEntityDescriptor
        {
            _descriptors[typeof(T)] = descriptor;
            EnsureTrackingList(typeof(T));
        }

        /// <summary>
        /// Returns the tracking list for <paramref name="archetype"/>, creating it only if absent.
        /// </summary>
        /// <remarks>
        /// Re-registering a descriptor used to install a fresh list, which orphaned every entity
        /// created under the previous one: Clear and Dispose only walk the lists still in the
        /// dictionary, so those entities were never destroyed and kept their EntityManager slot
        /// and every component they held for the lifetime of the World.
        /// </remarks>
        private Tracked EnsureTrackingList(Type archetype)
        {
            if (!_entitiesByArchetype.TryGetValue(archetype, out var tracked))
            {
                tracked = new Tracked();
                _entitiesByArchetype[archetype] = tracked;
            }
            return tracked;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private IEntityDescriptor EnsureDescriptor<T>() where T : IEntityDescriptor, new()
        {
            if (!_descriptors.TryGetValue(typeof(T), out var descriptor))
            {
                RegisterDescriptor<T>();
                descriptor = _descriptors[typeof(T)];
            }
            return descriptor;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity<T>() where T : IEntityDescriptor, new()
        {
            if (_disposed) ThrowDisposed();
            var descriptor = EnsureDescriptor<T>();
            SweepIfBacklogged();

            var entity = _entities.CreateEntity();
            try
            {
                descriptor.InitializeComponents(_entities, entity);
            }
            catch
            {
                // The caller gets no handle, so the entity would live on in the EntityManager
                // with whatever components the descriptor managed to add, untracked by any
                // archetype list and invisible to Clear and Dispose (ECS-07).
                _entities.DestroyEntity(entity);
                throw;
            }
            EnsureTrackingList(typeof(T)).Add(entity);
            _trackedCount++;
            return entity;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CreateEntities<T>(Span<Entity> buffer) where T : IEntityDescriptor, new()
        {
            if (_disposed) ThrowDisposed();
            var descriptor = EnsureDescriptor<T>();
            SweepIfBacklogged();
            var list = EnsureTrackingList(typeof(T));

            // All or nothing: a descriptor that throws on the n-th entity rolls the first n-1
            // back too, so the caller's buffer never holds a mix of live handles and defaults
            // and the tracking count never drifts from the list.
            // `created` counts entities actually written to the buffer, and is advanced only
            // after the write: rolling back `<= created` used to reach one slot past the last
            // write when CreateEntity itself threw, destroying whatever stale handle the
            // caller's buffer held there.
            int created = 0;
            try
            {
                while (created < buffer.Length)
                {
                    var entity = _entities.CreateEntity();
                    buffer[created] = entity;
                    created++;
                    descriptor.InitializeComponents(_entities, entity);
                }
            }
            catch
            {
                for (int i = 0; i < created; i++)
                {
                    _entities.DestroyEntity(buffer[i]);
                    buffer[i] = default;
                }
                throw;
            }

            for (int i = 0; i < buffer.Length; i++)
                list.Add(buffer[i]);
            _trackedCount += buffer.Length;
        }

        // A disposed manager re-registered descriptors and tracked entities that nothing would
        // clean up any more (M02-56).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowDisposed() => throw new ObjectDisposedException(nameof(ArchetypeManager));

        public Entity[] CreateEntities<T>(int count) where T : IEntityDescriptor, new()
        {
            if (_disposed) ThrowDisposed();
            var entities = new Entity[count];
            CreateEntities<T>(entities);
            return entities;
        }

        public void DestroyEntity<T>(Entity entity) where T : IEntityDescriptor
        {
            // The tracking list is not touched here. List<Entity>.Remove is a linear scan plus
            // an Array.Copy of everything after the hole, so destroying n entities of an
            // archetype one by one cost n^2/2 comparisons and n^2/2 element moves. The handle
            // is dropped instead by the sweep below, which recognises it because
            // EntityManager.Exists now rejects it — and which therefore also drops handles
            // destroyed through EntityManager or World directly, something the old Remove
            // could never see.
            _entities.DestroyEntity(entity);
            SweepIfBacklogged();
        }

        /// <summary>
        /// A snapshot of the live entities of archetype <typeparamref name="T"/>. Creating or
        /// destroying entities afterwards does not change it, so it can be walked while doing so.
        /// </summary>
        public IReadOnlyList<Entity> GetEntities<T>() where T : IEntityDescriptor
        {
            SweepIfStale();
            return _entitiesByArchetype.TryGetValue(typeof(T), out var tracked) ? tracked.GetSnapshot() : Array.Empty<Entity>();
        }

        /// <summary>
        /// Replaces the contents of <paramref name="results"/> with the live entities of archetype
        /// <typeparamref name="T"/>: the allocation-free form of <see cref="GetEntities{T}()"/>
        /// for a caller that reads every frame and owns the list.
        /// </summary>
        public void GetEntities<T>(List<Entity> results) where T : IEntityDescriptor
        {
            if (results == null) throw new ArgumentNullException(nameof(results));
            SweepIfStale();
            results.Clear();
            if (!_entitiesByArchetype.TryGetValue(typeof(T), out var tracked)) return;
            var entities = tracked.Entities;
            for (int i = 0; i < entities.Count; i++)
                results.Add(entities[i]);
        }

        public int GetEntityCount<T>() where T : IEntityDescriptor
        {
            SweepIfStale();
            return _entitiesByArchetype.TryGetValue(typeof(T), out var tracked) ? tracked.Entities.Count : 0;
        }

        /// <summary>
        /// Drops handles whose entity no longer exists, if any entity has been destroyed since
        /// the last sweep. Callers that hand tracked entities out must use this.
        /// </summary>
        private void SweepIfStale()
        {
            if (_entities.DestroyVersion != _lastSweptDestroyVersion)
                Sweep();
        }

        /// <summary>
        /// Sweeps only once enough entities have died to be worth it, so the create/destroy path
        /// stays O(1) amortised while the lists still cannot grow without bound.
        /// </summary>
        private void SweepIfBacklogged()
        {
            int pending = _entities.DestroyVersion - _lastSweptDestroyVersion;
            if (pending >= MinSweepBatch && pending >= (_trackedCount >> 1))
                Sweep();
        }

        private void Sweep()
        {
            _lastSweptDestroyVersion = _entities.DestroyVersion;

            int live = 0;
            foreach (var tracked in _entitiesByArchetype.Values)
            {
                var list = tracked.Entities;
                int write = 0;
                for (int read = 0; read < list.Count; read++)
                {
                    var entity = list[read];
                    if (!_entities.Exists(entity))
                        continue;
                    list[write++] = entity;
                }
                if (write < list.Count)
                {
                    list.RemoveRange(write, list.Count - write);
                    tracked.Snapshot = null;
                }
                live += write;
            }
            _trackedCount = live;
        }

        public bool HasDescriptor<T>() where T : IEntityDescriptor
        {
            return _descriptors.ContainsKey(typeof(T));
        }

        public void Clear()
        {
            foreach (var tracked in _entitiesByArchetype.Values)
            {
                // Detached before anything is destroyed: a destroy callback that reads this
                // manager runs the lazy sweep, which used to compact the list being walked here
                // and throw (M02-02). The walk goes over the snapshot instead.
                var entities = tracked.GetSnapshot();
                tracked.Entities.Clear();
                tracked.Snapshot = null;
                for (int i = 0; i < entities.Length; i++)
                    _entities.DestroyEntity(entities[i]);
            }

            // Entities a callback created during the walk are tracked and kept.
            int live = 0;
            foreach (var tracked in _entitiesByArchetype.Values)
                live += tracked.Entities.Count;
            _trackedCount = live;
            if (live == 0)
                _lastSweptDestroyVersion = _entities.DestroyVersion;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Clear();
            _descriptors.Clear();
            _entitiesByArchetype.Clear();
        }
    }
}
