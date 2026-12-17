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
        // Below this many entities CreateEntities loops over CreateEntity instead of calling the kernel.
        private const int MinKernelBatch = 8;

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
            if (count == 0) return;
            if (count < MinKernelBatch)
            {
                // A handful: the call into the kernel costs more than it saves.
                for (int i = 0; i < count; i++) entities[i] = CreateEntity();
                return;
            }

            // The same entities as a CreateEntity per slot: free-list indices first, popped from
            // the end, then fresh ones; each version is the slot's previous one plus one (see
            // CreateEntity: a fresh index can already carry a version left behind by Clear(), and
            // reusing 1 would alias a pre-Clear handle). One Burst pass instead of a checked
            // indexer call per field per entity.
            unsafe
            {
                int freeLength = _recycledIndices.Length;
                int fromFree = Math.Min(count, freeLength);
                int bad = BatchKernels.CreateEntities((int*)entities.GetUnsafePtr(), count,
                    (int*)_recycledIndices.GetUnsafeReadOnlyPtr(), freeLength,
                    (int*)_versions.GetUnsafePtr(), (byte*)_active.GetUnsafePtr(), _versions.Length, _nextEntityIndex);
                // The kernel checks every index before it writes anything, so nothing has changed.
                // A position inside the free-list part means the free list holds an index outside
                // the table; at fromFree, the fresh range does not fit the table.
                if (bad >= 0)
                    throw new IndexOutOfRangeException(bad < fromFree
                        ? $"CreateEntities: free-list index for slot {bad} is out of range of '{_versions.Length}' Length; the free list is corrupt."
                        : $"CreateEntities: fresh indices from {_nextEntityIndex} for {count - fromFree} entities do not fit the entity table of '{_versions.Length}' Length.");
                _recycledIndices.ResizeUninitialized(freeLength - fromFree);
                _nextEntityIndex += count - fromFree;
            }

            _entityCount += count;
        }

        /// <summary>
        /// Creates one entity per slot of <paramref name="entities"/> and gives entity i the
        /// component <c>components1[i]</c>: the same world as <see cref="CreateEntities(NativeArray{Entity})"/>
        /// followed by <see cref="AddComponents{T}(NativeArray{Entity}, NativeArray{T})"/>, without
        /// the per-entity liveness checks the general batch add makes (these entities were just
        /// created). The arrays must be the same length; when they are not, nothing is created.
        /// </summary>
        public void CreateEntities<T1>(NativeArray<Entity> entities, NativeArray<T1> components1)
            where T1 : unmanaged, IComponent
        {
            CheckSameLength(entities, components1.Length, nameof(components1));
            CreateEntities(entities);
            if (entities.Length == 0) return;   // no entity, no storage, as AddComponents
            unsafe { AddToCreated(entities, components1); }
        }

        /// <summary>
        /// Creates one entity per slot of <paramref name="entities"/> and gives entity i the
        /// components <c>components1[i]</c> and <c>components2[i]</c>: the same world as
        /// <see cref="CreateEntities(NativeArray{Entity})"/> followed by
        /// <see cref="AddComponents{T}(NativeArray{Entity}, NativeArray{T})"/> for each array, in
        /// order; see <see cref="CreateEntities{T1}(NativeArray{Entity}, NativeArray{T1})"/>.
        /// </summary>
        public void CreateEntities<T1, T2>(NativeArray<Entity> entities, NativeArray<T1> components1, NativeArray<T2> components2)
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
        {
            CheckSameLength(entities, components1.Length, nameof(components1));
            CheckSameLength(entities, components2.Length, nameof(components2));
            CreateEntities(entities);
            if (entities.Length == 0) return;
            unsafe
            {
                AddToCreated(entities, components1);
                AddToCreated(entities, components2);
            }
        }

        private static void CheckSameLength(NativeArray<Entity> entities, int length, string name)
        {
            if (length != entities.Length)
                throw new ArgumentException(
                    $"{name} must hold one value per entity ({entities.Length}), got {length}.", name);
        }

        private unsafe void AddToCreated<T>(NativeArray<Entity> entities, NativeArray<T> components) where T : unmanaged, IComponent
        {
            _store.GetOrCreateStorage<T>().AddBatchCreated((Entity*)entities.GetUnsafeReadOnlyPtr(), entities.Length,
                _versions.Length, (T*)components.GetUnsafeReadOnlyPtr());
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
        /// Destroys every entity in <paramref name="entities"/> that exists, leaving the world as a
        /// <see cref="DestroyEntity"/> per entity, in order, would: stale handles, repeats and
        /// <see cref="Entity.Null"/> are skipped, and indices are recycled in the same order.
        /// </summary>
        /// <remarks>
        /// Each component storage is walked once for the whole batch, waits for its jobs only
        /// when a destroyed entity is in it, and changes structurally once. With destroy
        /// callbacks attached (a <see cref="Reactive.ReactiveEntityManager"/>), which may destroy,
        /// create or clear from inside, each entity goes through <see cref="DestroyEntity"/>
        /// so every callback sees the world it saw before. Allocates nothing once the manager's
        /// batch buffer has grown to the batch size. Every storage's jobs are completed before
        /// anything changes, so a completion that throws leaves every entity alive. A storage's
        /// structural version moves once per batch; see the remarks on
        /// <see cref="AddComponents{T}(NativeArray{Entity}, T)"/>.
        /// </remarks>
        public void DestroyEntities(NativeArray<Entity> entities)
        {
            if (EntityDestroying != null)
            {
                for (int i = 0; i < entities.Length; i++)
                    DestroyEntity(entities[i]);
                return;
            }

            unsafe
            {
                int* indices = BatchBuffer(entities.Length);
                var source = (Entity*)entities.GetUnsafeReadOnlyPtr();
                int* versions = (int*)_versions.GetUnsafeReadOnlyPtr();
                byte* active = (byte*)_active.GetUnsafeReadOnlyPtr();
                int length = _versions.Length, n = 0;
                for (int i = 0; i < entities.Length; i++)
                {
                    int index = source[i].Index;
                    if (index <= 0 || index >= length || active[index] != 1 || versions[index] != source[i].Version)
                        continue;
                    indices[n++] = index;   // a repeat stays in for now; RetireIndices drops it
                }
                RetireIndices(indices, n);
            }
        }

        /// <summary>
        /// Destroys every entity that holds <typeparamref name="T"/>, in the storage's dense
        /// order, as <see cref="DestroyEntities"/> does. Strada's "query" for a batch is a
        /// component storage: the entities holding <typeparamref name="T"/> are its members.
        /// </summary>
        public void DestroyAllWith<T>() where T : unmanaged, IComponent
        {
            var storage = _store.TryGetStorage<T>();
            if (storage == null || storage.Count == 0) return;

            unsafe
            {
                // Copied first: destroying removes from the storage being read.
                ref var set = ref storage.GetSparseSetForSchedule();
                int n = set.Count;
                if (EntityDestroying != null)
                {
                    // Handles taken up front, so a callback that destroys or creates during the
                    // walk meets a stale handle (a no-op), never a recycled index. Not in the
                    // shared batch buffer: a callback may run a batch of its own, so each
                    // callback nesting depth has a kept buffer of its own.
                    var handles = HandleBuffer(n);
                    int* members = set.GetDenseEntityReadOnlyPtr();
                    var target = (Entity*)handles.GetUnsafePtr();
                    for (int i = 0; i < n; i++) target[i] = GetEntity(members[i]);
                    _handleDepth++;
                    try { DestroyEntities(handles.AsArray()); }
                    finally { _handleDepth--; }
                    return;
                }

                int* indices = BatchBuffer(n);
                int live = LiveMembers(set.GetDenseEntityReadOnlyPtr(), n, indices);
                RetireIndices(indices, live);
            }
        }

        /// <summary>
        /// Copies the live entities among <paramref name="members"/> (a storage's dense indices)
        /// into <paramref name="target"/>, in order. A member is normally live (a destroy removes
        /// it from every storage), but a component restored onto a retired index is not, and the
        /// per-entity loop would skip it.
        /// </summary>
        private unsafe int LiveMembers(int* members, int n, int* target)
        {
            byte* active = (byte*)_active.GetUnsafeReadOnlyPtr();
            int length = _active.Length, live = 0;
            for (int i = 0; i < n; i++)
            {
                int index = members[i];
                if (index > 0 && index < length && active[index] == 1) target[live++] = index;
            }
            return live;
        }

        /// <summary>
        /// The second half of a batch destroy, given live indices (repeats allowed). Every job of
        /// every storage the batch touches is completed before anything changes, so a completion
        /// that fails leaves the entities, their components and the count as they were. Then
        /// repeats are dropped, in order, and the rest retired.
        /// </summary>
        private unsafe void RetireIndices(int* indices, int n)
        {
            if (n == 0) return;
            _store.CompleteJobsOf(indices, n);

            byte* active = (byte*)_active.GetUnsafePtr();
            int unique = 0;
            for (int i = 0; i < n; i++)
            {
                int index = indices[i];
                if (active[index] != 1) continue;   // a repeat earlier in the batch retired it
                active[index] = 0;
                indices[unique++] = index;
            }
            n = unique;
            try
            {
                _store.RemoveEntities(indices, n);
            }
            catch
            {
                // The entities are retired already; a storage the walk did not reach still holds
                // them, so no storage may be trusted to hold live entities only.
                _store.MarkAllMembershipUnverified();
                throw;
            }
            _recycledIndices.AddRange(indices, n);
            _entityCount -= n;
            // One step per entity, as DestroyEntity counts: ArchetypeManager reads the
            // difference as the number of destroys since its last sweep.
            _destroyVersion += n;
        }

        // Scratch for the batch paths, grown on demand and kept, so a batch of a size seen
        // before allocates nothing.
        private NativeList<int> _batchBuffer;

        // One kept handle buffer per callback nesting depth, for the reactive DestroyAllWith.
        private List<NativeList<Entity>> _handleBuffers;
        private int _handleDepth;
        private int _handleBuffersMade;   // read by a test: a warmed call must not make another

        private NativeList<Entity> HandleBuffer(int length)
        {
            _handleBuffers ??= new List<NativeList<Entity>>(2);
            while (_handleBuffers.Count <= _handleDepth)
            {
                _handleBuffers.Add(new NativeList<Entity>(Math.Max(length, 64), Allocator.Persistent));
                _handleBuffersMade++;
            }
            var buffer = _handleBuffers[_handleDepth];
            buffer.ResizeUninitialized(length);
            _handleBuffers[_handleDepth] = buffer;   // the list header is a struct copy
            return buffer;
        }

        private unsafe int* BatchBuffer(int length)
        {
            if (!_batchBuffer.IsCreated)
                _batchBuffer = new NativeList<int>(Math.Max(length, 64), Allocator.Persistent);
            _batchBuffer.ResizeUninitialized(length);
            return (int*)_batchBuffer.GetUnsafePtr();
        }

        /// <summary>
        /// Writes each handle's index into the batch buffer, or -1 for a handle that does not
        /// exist, keeping positions aligned with <paramref name="entities"/>.
        /// </summary>
        private unsafe int* LiveIndices(NativeArray<Entity> entities, out int live)
        {
            int* indices = BatchBuffer(entities.Length);
            var source = (Entity*)entities.GetUnsafeReadOnlyPtr();
            int* versions = (int*)_versions.GetUnsafeReadOnlyPtr();
            byte* active = (byte*)_active.GetUnsafeReadOnlyPtr();
            int length = _versions.Length;
            live = 0;
            for (int i = 0; i < entities.Length; i++)
            {
                int index = source[i].Index;
                bool exists = index > 0 && index < length && active[index] == 1 && versions[index] == source[i].Version;
                indices[i] = exists ? index : -1;
                if (exists) live++;
            }
            return indices;
        }

        /// <summary>
        /// Adds <typeparamref name="T"/> with its default value (a tag, typically) to every
        /// existing entity in <paramref name="entities"/>; see <see cref="AddComponents{T}(NativeArray{Entity}, T)"/>.
        /// </summary>
        public void AddComponents<T>(NativeArray<Entity> entities) where T : unmanaged, IComponent
            => AddComponents(entities, default(T));

        /// <summary>
        /// Adds <paramref name="component"/> to every existing entity in <paramref name="entities"/>,
        /// leaving the world as an <see cref="AddComponent{T}(Entity, T)"/> per entity, in order,
        /// would: dead handles are skipped, an entity that already holds the component has it
        /// overwritten. The storage waits for its jobs once, grows its arrays at most once and
        /// changes structurally once. Allocates nothing in steady state.
        /// </summary>
        /// <remarks>
        /// Structural version: every batch method here (add, remove, destroy, and their
        /// by-component forms) moves each storage's <c>StructuralVersion</c> once per batch, where
        /// the per-entity loop moves it once per change. The version means "changed since you
        /// last looked", which queries and the alignment memo compare for equality only; it is
        /// not a count of changes.
        /// </remarks>
        public void AddComponents<T>(NativeArray<Entity> entities, T component) where T : unmanaged, IComponent
        {
            unsafe { AddBatch(entities, null, component); }
        }

        /// <summary>
        /// Adds <c>components[i]</c> to <c>entities[i]</c> for every existing entity, as
        /// <see cref="AddComponents{T}(NativeArray{Entity}, T)"/> does with one value. The two
        /// arrays must be the same length.
        /// </summary>
        public void AddComponents<T>(NativeArray<Entity> entities, NativeArray<T> components) where T : unmanaged, IComponent
        {
            if (components.Length != entities.Length)
                throw new ArgumentException(
                    $"components must hold one value per entity ({entities.Length}), got {components.Length}.", nameof(components));
            unsafe { AddBatch(entities, (T*)components.GetUnsafeReadOnlyPtr(), default); }
        }

        private unsafe void AddBatch<T>(NativeArray<Entity> entities, T* values, T single) where T : unmanaged, IComponent
        {
            var handles = (Entity*)entities.GetUnsafeReadOnlyPtr();
            // No live entity, no storage: the per-entity loop would not have created one either.
            // Normally the first handle is live and this costs one check.
            int first = 0;
            while (first < entities.Length && !Exists(handles[first])) first++;
            if (first == entities.Length) return;
            // Liveness is checked again, per handle, inside the batch (the kernel reads the same
            // version and active arrays), so no index list is built first.
            _store.GetOrCreateStorage<T>().AddBatch(handles + first, entities.Length - first,
                (int*)_versions.GetUnsafeReadOnlyPtr(), (byte*)_active.GetUnsafeReadOnlyPtr(), _versions.Length,
                values != null ? values + first : null, single);
        }

        /// <summary>
        /// Adds <typeparamref name="T"/> with its default value to every entity that holds
        /// <typeparamref name="TWith"/>; see <see cref="AddComponentToAllWith{TWith, T}(T)"/>.
        /// </summary>
        public void AddComponentToAllWith<TWith, T>() where TWith : unmanaged, IComponent where T : unmanaged, IComponent
            => AddComponentToAllWith<TWith, T>(default);

        /// <summary>
        /// Adds <paramref name="component"/> to every entity that holds <typeparamref name="TWith"/>,
        /// in that storage's dense order, as <see cref="AddComponents{T}(NativeArray{Entity}, T)"/>
        /// does for a handle array. The by-component form of a batch: no handles are needed.
        /// </summary>
        public void AddComponentToAllWith<TWith, T>(T component) where TWith : unmanaged, IComponent where T : unmanaged, IComponent
        {
            var source = _store.TryGetStorage<TWith>();
            if (source == null || source.Count == 0) return;

            unsafe
            {
                // Reading the filter's membership while its jobs run is safe (jobs write component
                // data, never membership). The members are block-copied first, so the batch never
                // reads the filter's dense array while it writes the target's: when the filter IS
                // the target they are the same array. A member on a retired index is skipped by
                // the batch itself, as the per-entity loop over live entities would skip it.
                // An empty target and a source whose members are all live, with exact sparse arrays on
                // both sides: the loop's result is the source's membership, so it is copied in
                // blocks. Known without reading the members unless something that cannot vouch for
                // them touched either storage (see ComponentStorage.EnsureKnownExactAndAllLive);
                // otherwise checked here, once, and trusted again until that happens.
                var target = _store.TryGetStorage<T>();
                byte* active = (byte*)_active.GetUnsafeReadOnlyPtr();
                if (!ReferenceEquals(target, source) && (target == null || target.Count == 0)
                    && source.EnsureKnownExactAndAllLive(active, _active.Length))
                {
                    target ??= _store.GetOrCreateStorage<T>();   // there is a live member: the loop creates it too
                    if (target.EnsureKnownExactAndAllLive(active, _active.Length))
                    {
                        target.CopyMembershipFrom(source, component);
                        return;
                    }
                }

                ref var set = ref source.GetSparseSetForSchedule();
                int n = set.Count;
                int* members = set.GetDenseEntityReadOnlyPtr();
                int first = 0;
                while (first < n && !IsActiveIndex(members[first])) first++;
                if (first == n) return;   // no live member: no storage, as in the loop
                // A block copy, not a filtered one: the batch skips a dead member itself.
                int* indices = BatchBuffer(n - first);
                UnsafeUtility.MemCpy(indices, members + first, (long)(n - first) * sizeof(int));
                _store.GetOrCreateStorage<T>().AddBatchToMembers(indices, n - first,
                    (byte*)_active.GetUnsafeReadOnlyPtr(), _active.Length, component);
            }
        }

        /// <summary>
        /// Removes <typeparamref name="T"/> from every existing entity in <paramref name="entities"/>,
        /// leaving the world as a <see cref="RemoveComponent{T}"/> per entity, in order, would
        /// (the same dense order). The storage waits for its jobs only when one of the entities
        /// holds the component, and changes structurally once. Allocates nothing in steady state.
        /// </summary>
        public void RemoveComponents<T>(NativeArray<Entity> entities) where T : unmanaged, IComponent
        {
            var storage = _store.TryGetStorage<T>();
            if (storage == null || storage.Count == 0) return;
            unsafe
            {
                int* indices = LiveIndices(entities, out int live);
                if (live > 0) storage.RemoveBatch(indices, entities.Length);
            }
        }

        /// <summary>
        /// Removes <typeparamref name="T"/> from every entity that holds it, leaving the entities
        /// alive: one job sync and one structural change.
        /// </summary>
        public void RemoveComponentFromAll<T>() where T : unmanaged, IComponent
        {
            var storage = _store.TryGetStorage<T>();
            if (storage == null || storage.Count == 0) return;
            unsafe
            {
                // Live members only, in the dense order of the snapshot, as the per-entity loop
                // removes them: a component restored onto a retired index stays. When every
                // member is live (the normal case) that is the whole storage, and Clear does it.
                // Every member live and the sparse array exact, known without reading them: no
                // per-member work.
                if (storage.IsKnownExactAndAllLive())
                {
                    storage.ClearExact();
                    return;
                }

                ref var set = ref storage.GetSparseSetForSchedule();
                int n = set.Count;
                // The normal case, every member live, in one pass. The first member is checked
                // here so a storage with no live member does not wait for its jobs (M02-05);
                // with one live member the loop would wait as well.
                if (IsActiveIndex(set.GetDenseEntityReadOnlyPtr()[0])
                    && storage.ClearIfAllLive((byte*)_active.GetUnsafeReadOnlyPtr(), _active.Length))
                    return;
                int* indices = BatchBuffer(n);
                int live = LiveMembers(set.GetDenseEntityReadOnlyPtr(), n, indices);
                if (live == n) storage.Clear();
                else if (live > 0) storage.RemoveBatch(indices, live);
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
            + (_recycledIndices.IsCreated ? (long)_recycledIndices.Capacity * sizeof(int) : 0)
            + (_batchBuffer.IsCreated ? (long)_batchBuffer.Capacity * sizeof(int) : 0)
            + HandleBufferBytes();

        private long HandleBufferBytes()
        {
            if (_handleBuffers == null) return 0;
            long total = 0;
            for (int i = 0; i < _handleBuffers.Count; i++)
                total += (long)_handleBuffers[i].Capacity * UnsafeUtility.SizeOf<Entity>();
            return total;
        }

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
            storage.AddLive(entity.Index, default);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddComponent<T>(Entity entity, T component) where T : unmanaged, IComponent
        {
            if (!Exists(entity))
                return;

            var storage = _store.GetOrCreateStorage<T>();
            storage.AddLive(entity.Index, component);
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
            if (_batchBuffer.IsCreated) _batchBuffer.Dispose();
            if (_handleBuffers != null)
            {
                for (int i = 0; i < _handleBuffers.Count; i++) _handleBuffers[i].Dispose();
                _handleBuffers = null;
            }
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

            // Clear() runs reactive OnRemove callbacks, which are user code and can reach the
            // caller's arrays: what is applied must be what was validated (M02-54).
            activeIndices = (int[])activeIndices.Clone();
            versions = (int[])versions.Clone();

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
