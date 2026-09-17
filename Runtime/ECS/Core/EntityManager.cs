using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Strada.Core.ECS.Storage;

namespace Strada.Core.ECS.Core
{
    /// <remarks>
    /// FRAMEWORK DESIGN: EntityManager is intentionally not thread-safe. Strada's ECS
    /// follows the Unity main-thread model — entity creation, destruction, and component
    /// add/remove must happen on the main thread or be deferred through an
    /// <see cref="Strada.Core.ECS.Jobs.EntityCommandBuffer"/> recorded inside a job and
    /// played back on the main thread. Adding locks to the hot path would erase the
    /// SparseSet's cache-friendly performance characteristics.
    /// </remarks>
    public sealed class EntityManager : IDisposable
    {
        private const int InitialCapacity = 1024;

        /// <summary>
        /// Upper bound on the entity index space. Capacity growth is clamped to this, and any
        /// request beyond it throws rather than overflowing into a negative allocation size.
        /// </summary>
        public const int MaxEntityCapacity = int.MaxValue / 2;

        private NativeArray<int> _versions;
        private NativeArray<byte> _active;
        private NativeList<int> _recycledIndices;
        private int _nextEntityIndex;
        private int _entityCount;
        private int _destroyVersion;
        private readonly ComponentStore _store;
        private bool _disposed;

        public int EntityCount => _entityCount;
        public ComponentStore Store => _store;

        /// <summary>
        /// Counter bumped on every entity retirement (a successful <see cref="DestroyEntity"/>
        /// or a <see cref="Clear"/>).
        /// </summary>
        /// <remarks>
        /// Anything that caches entity handles outside the EntityManager — the ArchetypeManager's
        /// per-archetype tracking lists, for instance — has no way to learn that a handle it holds
        /// was destroyed through the EntityManager directly. Comparing this counter against a
        /// remembered value tells such a cache, in O(1), whether a revalidation sweep is needed.
        /// </remarks>
        internal int DestroyVersion => _destroyVersion;

        public EntityManager() : this(InitialCapacity) { }

        public EntityManager(int initialCapacity)
        {
            // A zero or negative capacity would make the doubling growth in EnsureCapacity
            // unable to ever reach the requested size.
            if (initialCapacity <= 0)
                throw new ArgumentOutOfRangeException(nameof(initialCapacity),
                    $"Initial entity capacity must be positive (got {initialCapacity}).");
            if (initialCapacity > MaxEntityCapacity)
                throw new ArgumentOutOfRangeException(nameof(initialCapacity),
                    $"Initial entity capacity {initialCapacity} exceeds the maximum of {MaxEntityCapacity}.");

            _versions = new NativeArray<int>(initialCapacity, Allocator.Persistent);
            _active = new NativeArray<byte>(initialCapacity, Allocator.Persistent);
            _recycledIndices = new NativeList<int>(256, Allocator.Persistent);
            _nextEntityIndex = 1;
            _entityCount = 0;
            _store = new ComponentStore();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity CreateEntity()
        {
            int index;
            int version;

            if (_recycledIndices.Length > 0)
            {
                index = _recycledIndices[_recycledIndices.Length - 1];
                _recycledIndices.RemoveAt(_recycledIndices.Length - 1);
                version = _versions[index] + 1;
            }
            else
            {
                index = _nextEntityIndex++;
                EnsureCapacity(index + 1);
                // Not a hard-coded 1: Clear() retires the whole index space by bumping every
                // version rather than zeroing it, so a "fresh" index may already carry the
                // version of a previous generation. Restarting at 1 there would re-issue a
                // handle that is byte-identical to one handed out before the Clear.
                version = _versions[index] + 1;
            }

            _versions[index] = version;
            _active[index] = 1;
            _entityCount++;

            return new Entity(index, version);
        }

        /// <summary>
        /// Creates multiple entities at once for better performance when spawning many entities.
        /// </summary>
        public void CreateEntities(NativeArray<Entity> entities)
        {
            int count = entities.Length;
            if (count < 0 || _nextEntityIndex > int.MaxValue - count)
                throw new ArgumentException("Entity count overflow");

            EnsureCapacity(_nextEntityIndex + count);

            for (int i = 0; i < count; i++)
            {
                int index;
                int version;

                if (_recycledIndices.Length > 0)
                {
                    index = _recycledIndices[_recycledIndices.Length - 1];
                    _recycledIndices.RemoveAt(_recycledIndices.Length - 1);
                    version = _versions[index] + 1;
                }
                else
                {
                    index = _nextEntityIndex++;
                    // See CreateEntity: a fresh index can already carry a version left behind
                    // by Clear(), and reusing 1 would alias a pre-Clear handle.
                    version = _versions[index] + 1;
                }

                _versions[index] = version;
                _active[index] = 1;
                entities[i] = new Entity(index, version);
            }

            _entityCount += count;
        }

        /// <summary>
        /// Raised for an entity that is about to be destroyed, while it still exists. Layers
        /// that keep per-entity state outside the component store (the reactive storages)
        /// hook this so a destroy through this manager, the World or a command buffer clears
        /// their state too; keyed by index alone, that state used to survive the entity and
        /// surface on the next entity issued the same index (ECS-02).
        /// </summary>
        internal event Action<Entity> EntityDestroying;

        /// <summary>Raised at the start of <see cref="Clear"/>, before any state is dropped.</summary>
        internal event Action Clearing;

        // Indices whose EntityDestroying callbacks are running right now. A callback that
        // destroys the same entity again (directly, or through another entity's callback)
        // used to find it still live, recycle the index a second time and decrement the
        // count twice; the second call is now a no-op.
        private readonly HashSet<int> _destroying = new HashSet<int>();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void DestroyEntity(Entity entity)
        {
            if (!Exists(entity))
                return;

            var destroying = EntityDestroying;
            if (destroying != null)
            {
                if (!RaiseDestroying(destroying, entity))
                    return;
                // A callback may have cleared the world, or destroyed and re-created this
                // index (a new version). Either way THIS entity is gone; finishing the
                // removal would decrement the count a second time or destroy the newcomer.
                if (!Exists(entity))
                    return;
            }

            _store.RemoveEntity(entity.Index);
            _active[entity.Index] = 0;
            _recycledIndices.Add(entity.Index);
            _entityCount--;
            _destroyVersion++;
        }

        /// <summary>Runs the destroy callbacks; false when this entity is already mid-destroy.</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private bool RaiseDestroying(Action<Entity> callbacks, Entity entity)
        {
            if (!_destroying.Add(entity.Index))
                return false;
            try
            {
                callbacks(entity);
            }
            finally
            {
                _destroying.Remove(entity.Index);
            }
            return true;
        }

        /// <summary>
        /// Destroys multiple entities at once for better performance.
        /// </summary>
        public void DestroyEntities(NativeArray<Entity> entities)
        {
            for (int i = 0; i < entities.Length; i++)
            {
                DestroyEntity(entities[i]);
            }
        }

        /// <summary>
        /// Native bytes this manager holds for entity bookkeeping — versions, the active
        /// flags and the free list — as opposed to component data, which
        /// <see cref="ComponentStore.AllocatedBytes"/> reports. A per-entity memory figure
        /// that counts only the components misses this (QA-02).
        /// </summary>
        public long NativeAllocatedBytes =>
            (_versions.IsCreated ? (long)_versions.Length * sizeof(int) : 0)
            + (_active.IsCreated ? (long)_active.Length * sizeof(byte) : 0)
            + (_recycledIndices.IsCreated ? (long)_recycledIndices.Capacity * sizeof(int) : 0);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool Exists(Entity entity)
        {
            if (entity.Index <= 0 || entity.Index >= _versions.Length)
                return false;

            return _active[entity.Index] == 1 && _versions[entity.Index] == entity.Version;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public Entity GetEntity(int index)
        {
            if (index <= 0 || index >= _versions.Length || _active[index] == 0)
                return Entity.Null;

            return new Entity(index, _versions[index]);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                return;

            var storage = _store.GetOrCreateStorage<T>();
            storage.Add(entity.Index, default);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                return;

            var storage = _store.GetOrCreateStorage<T>();
            storage.Add(entity.Index, component);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void RemoveComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                return;

            var storage = _store.TryGetStorage<T>();
            storage?.Remove(entity.Index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool HasComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                return false;

            var storage = _store.TryGetStorage<T>();
            return storage != null && storage.Contains(entity.Index);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public T GetComponent<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                ThrowEntityNotExists(entity);

            var storage = _store.TryGetStorage<T>()
                          ?? throw new InvalidOperationException(
                              $"Entity {entity.Index} does not have component {typeof(T).Name}");
            return storage.Get(entity.Index);
        }

        /// <summary>
        /// Gets a reference to a component, allowing direct modification without copy.
        /// Includes entity version validation for safety.
        /// WARNING: The reference becomes invalid if the entity is destroyed or component removed.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ref T GetComponentRef<T>(Entity entity) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                ThrowEntityNotExists(entity);

            var storage = _store.TryGetStorage<T>();
            if (storage == null || !storage.Contains(entity.Index))
                ThrowComponentNotFound<T>(entity);

            return ref storage.GetRef(entity.Index);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowEntityNotExists(Entity entity) =>
            throw new InvalidOperationException($"Entity {entity.Index}:{entity.Version} does not exist or version mismatch");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowComponentNotFound<T>(Entity entity) =>
            throw new InvalidOperationException($"Entity {entity.Index} does not have component {typeof(T).Name}");

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                return;

            var storage = _store.TryGetStorage<T>()
                          ?? throw new InvalidOperationException(
                              $"Entity {entity.Index} does not have component {typeof(T).Name}");
            storage.Set(entity.Index, component);
        }

        /// <summary>
        /// Gets all active entity indices. Allocates a managed list for compatibility.
        /// For performance-critical code, use GetAllEntities(List&lt;int&gt;) or
        /// GetActiveEntitiesNonAlloc instead.
        /// </summary>
        /// <remarks>
        /// Two allocations per call: the list itself, plus a boxed <c>List&lt;int&gt;.Enumerator</c>
        /// at every foreach, because the declared return type is an interface rather than the
        /// concrete list.
        /// </remarks>
        public IEnumerable<int> GetAllEntities()
        {
            var result = new List<int>(_entityCount);
            for (int i = 1; i < _nextEntityIndex; i++)
            {
                if (_active[i] == 1)
                    result.Add(i);
            }
            return result;
        }

        /// <summary>
        /// Fills <paramref name="output"/> with the active entity indices, clearing it first.
        /// </summary>
        /// <remarks>
        /// The <see cref="IEnumerable{T}"/> overload allocates a fresh list per call and, because
        /// its static type is an interface, boxes <c>List&lt;int&gt;.Enumerator</c> at every
        /// foreach. A caller that holds on to its list allocates nothing here after the first
        /// call, and foreach over the caller's List binds the struct enumerator.
        /// </remarks>
        public void GetAllEntities(List<int> output)
        {
            if (output == null) throw new ArgumentNullException(nameof(output));

            output.Clear();
            for (int i = 1; i < _nextEntityIndex; i++)
            {
                if (_active[i] == 1)
                    output.Add(i);
            }
        }

        /// <summary>
        /// Gets active entity indices without allocation. Caller provides the output array.
        /// Returns the number of active entities written.
        /// </summary>
        public int GetActiveEntitiesNonAlloc(NativeArray<int> output)
        {
            int written = 0;
            int maxWrite = output.Length;

            for (int i = 1; i < _nextEntityIndex && written < maxWrite; i++)
            {
                if (_active[i] == 1)
                    output[written++] = i;
            }

            return written;
        }

        public void Clear()
        {
            Clearing?.Invoke();

            _store.Clear();

            unsafe
            {
                // The size is computed in long: at MaxEntityCapacity the int product would
                // overflow to a negative byte count.
                UnsafeUtility.MemClear(_active.GetUnsafePtr(), (long)_active.Length * sizeof(byte));
            }

            // Versions are retired, not zeroed. The version is the only thing distinguishing a
            // reissued index from the handle that previously held it; wiping it while
            // _nextEntityIndex restarts at 1 would make the first entity created after this
            // Clear byte-identical to the first entity ever created, so every stale handle from
            // before the Clear would pass Exists() against an unrelated new entity.
            int used = Math.Min(_nextEntityIndex, _versions.Length);
            for (int i = 1; i < used; i++)
                _versions[i]++;

            _recycledIndices.Clear();
            _nextEntityIndex = 1;
            _entityCount = 0;
            _destroyVersion++;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            _store.Dispose();

            if (_versions.IsCreated) _versions.Dispose();
            if (_active.IsCreated) _active.Dispose();
            if (_recycledIndices.IsCreated) _recycledIndices.Dispose();
        }

        /// <summary>
        /// O(1) existence check by raw entity index, without the version component.
        /// </summary>
        /// <remarks>
        /// Tooling that tracks bare indices needs this. The alternative was
        /// GetAllEntities().Contains(index), which allocates a list of every live entity and
        /// scans it linearly — quadratic when called once per tracked entity.
        /// </remarks>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public bool ExistsIndex(int index) => IsActiveIndex(index);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool IsActiveIndex(int index)
        {
            return index > 0 && index < _active.Length && _active[index] == 1;
        }

        private void EnsureCapacity(int required)
        {
            if (required <= _versions.Length)
                return;

            if (required > MaxEntityCapacity)
                throw new ArgumentOutOfRangeException(nameof(required),
                    $"Requested entity capacity {required} exceeds the maximum of {MaxEntityCapacity}.");

            // Grow in long so the doubling cannot overflow into a negative value, and clamp
            // inside the loop. A clamp placed after the loop is unreachable: an overflowed
            // (or zero) capacity never satisfies the loop condition, so the loop never exits.
            long newCapacity = _versions.Length > 0 ? _versions.Length : 1;
            while (newCapacity < required)
            {
                newCapacity *= 2;
                if (newCapacity > MaxEntityCapacity)
                {
                    newCapacity = MaxEntityCapacity;
                    break;
                }
            }

            int capacity = (int)newCapacity;
            var newVersions = new NativeArray<int>(capacity, Allocator.Persistent);
            var newActive = new NativeArray<byte>(capacity, Allocator.Persistent);

            NativeArray<int>.Copy(_versions, newVersions, _versions.Length);
            NativeArray<byte>.Copy(_active, newActive, _active.Length);

            _versions.Dispose();
            _active.Dispose();

            _versions = newVersions;
            _active = newActive;
        }
        /// <summary>
        /// Checks a snapshot's entity state without touching this manager. Returns null when
        /// <see cref="RestoreState"/> would accept it, otherwise the reason it would not.
        /// A caller that restores in two steps (validate everything, then apply) uses this
        /// so a bad snapshot never costs the world that was live before the restore.
        /// </summary>
        public static string ValidateRestoreState(int nextEntityIndex, int[] activeIndices, int[] versions)
        {
            if (activeIndices == null) return "activeIndices is null";
            if (versions == null) return "versions is null";
            if (nextEntityIndex < 1 || nextEntityIndex > MaxEntityCapacity)
                return $"nextEntityIndex must be in [1, {MaxEntityCapacity}] (got {nextEntityIndex})";
            // CaptureState writes exactly [0, nextEntityIndex) versions; anything shorter
            // leaves live entities without a version, anything longer describes indices the
            // snapshot says were never issued.
            if (versions.Length != nextEntityIndex)
                return $"versions.Length must equal nextEntityIndex ({nextEntityIndex}), got {versions.Length}";
            if (activeIndices.Length >= nextEntityIndex)
                return $"{activeIndices.Length} active indices cannot fit below nextEntityIndex {nextEntityIndex}";
            // Every index below nextEntityIndex was issued once, so its version is at least 1
            // whether the entity is still live or not; a 0 or negative version would be
            // handed out again unchanged when the slot is reused.
            for (int i = 1; i < nextEntityIndex; i++)
            {
                if (versions[i] < 1)
                    return $"index {i} has version {versions[i]}; every issued index carries a version of at least 1";
            }

            var seen = new HashSet<int>(activeIndices.Length);
            for (int i = 0; i < activeIndices.Length; i++)
            {
                int idx = activeIndices[i];
                // Index 0 is never issued; anything at or above nextEntityIndex was never
                // issued either; a duplicate would count one entity twice.
                if (idx < 1 || idx >= nextEntityIndex)
                    return $"active index {idx} is outside [1, {nextEntityIndex})";
                if (!seen.Add(idx))
                    return $"active index {idx} appears more than once";
                if (versions[idx] < 1)
                    return $"active index {idx} has version {versions[idx]}; a live entity's version is at least 1";
            }
            return null;
        }

        /// <summary>
        /// Replaces this manager's entity state with a snapshot's. The whole input is validated
        /// before anything is cleared (<see cref="ValidateRestoreState"/>): a duplicate index,
        /// an index at or beyond nextEntityIndex, or a versions array of the wrong length used
        /// to be accepted after the live world had already been wiped, leaving EntityCount,
        /// Exists and enumeration disagreeing with each other (ECS-05). Component data is not
        /// restored here; see <see cref="ComponentStore.RestoreComponentBoxed"/>.
        ///
        /// This is a rewind for debugging, not a general rollback: handles created after the
        /// snapshot are invalid once it is restored, but the snapshot's versions are restored
        /// as they were, so a later CreateEntity can reissue such a handle's index and version
        /// and make it valid again. A rollback that must keep every post-snapshot handle dead
        /// needs an epoch on top of the version, which this does not provide.
        /// </summary>
        public void RestoreState(int nextEntityIndex, int[] activeIndices, int[] versions)
        {
            var problem = ValidateRestoreState(nextEntityIndex, activeIndices, versions);
            if (problem != null) throw new ArgumentException($"Snapshot rejected: {problem}.");

            Clear();

            EnsureCapacity(nextEntityIndex);
            _nextEntityIndex = nextEntityIndex;

            for (int i = 0; i < versions.Length; i++)
                _versions[i] = versions[i];

            for (int i = 0; i < activeIndices.Length; i++)
            {
                _active[activeIndices[i]] = 1;
                _entityCount++;
            }

            // Every index below nextEntityIndex that is not live was issued once and destroyed
            // before the snapshot. Clear() emptied the free list, so without this the next
            // CreateEntity took a fresh index past nextEntityIndex and every restore grew the
            // index space and the sparse sets a little more (ECS-04). The snapshot does not
            // record the free list's order, so it is rebuilt ascending: the lowest free index
            // is reissued first, which may differ from the order destruction would have left.
            for (int i = nextEntityIndex - 1; i >= 1; i--)
            {
                if (_active[i] == 0)
                    _recycledIndices.Add(i);
            }
        }
        public void CaptureState(out int nextEntityIndex, out int[] activeIndices, out int[] versions)
        {
            nextEntityIndex = _nextEntityIndex;

            int activeCount = 0;
            for (int i = 1; i < _nextEntityIndex; i++)
            {
                if (_active[i] == 1) activeCount++;
            }

            // Counted first so the array is sized exactly. Building a List and calling ToArray
            // allocated the active set twice.
            activeIndices = new int[activeCount];
            int written = 0;
            for (int i = 1; i < _nextEntityIndex && written < activeCount; i++)
            {
                if (_active[i] == 1) activeIndices[written++] = i;
            }

            // Only [0, _nextEntityIndex) carries meaning. _versions.ToArray() copied the whole
            // capacity, which EnsureCapacity doubles and never shrinks — a world that briefly
            // peaked at 600k entities produced a 4 MB int[] on the large object heap per
            // snapshot, most of it zeroes.
            versions = new int[_nextEntityIndex];
            NativeArray<int>.Copy(_versions, 0, versions, 0, _nextEntityIndex);
        }
    }
}
