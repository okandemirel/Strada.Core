using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace Strada.Core.ECS.Storage
{
    /// <summary>
    /// Non-generic access to one component's data as a boxed object, for the Type-keyed
    /// editor paths (inspector, hot reload, time machine).
    /// </summary>
    /// <remarks>
    /// Those paths used to reach <c>ComponentStorage&lt;T&gt;.Get</c>/<c>Set</c> by reflection.
    /// Besides the per-call member lookup and object[] allocation, that made them depend on
    /// metadata IL2CPP managed stripping is free to remove: GetMethod would return null in a
    /// player and the call silently returned null or did nothing, while working in the Editor.
    /// </remarks>
    internal interface IBoxedComponentAccess
    {
        object GetBoxed(int entityIndex);
        void SetBoxed(int entityIndex, object value);
        /// <summary>True when <paramref name="value"/> is a boxed instance of this storage's component type.</summary>
        bool AcceptsBoxed(object value);
        /// <summary>Writes the value whether or not the entity already holds the component: Set when it does, Add when it does not.</summary>
        void RestoreBoxed(int entityIndex, object value);
    }

    /// <summary>
    /// Batch removal for the store's destroy path, without widening the public
    /// <see cref="IComponentStorage"/>.
    /// </summary>
    internal unsafe interface IBatchRemovableStorage
    {
        /// <summary>Removes every member among <paramref name="indices"/>; see <see cref="ComponentStorage{T}.RemoveBatch"/>.</summary>
        int RemoveBatch(int* indices, int count);

        /// <summary>Completes this storage's pending jobs if any of <paramref name="indices"/> is a member.</summary>
        void CompleteJobsIfAnyMember(int* indices, int count);

        /// <summary>See <see cref="ComponentStorage{T}.MarkMembershipUnverified"/>.</summary>
        void MarkMembershipUnverified();
    }

    /// <summary>
    /// Allocates the dense per-component-type ids used to index a store's storage array.
    /// </summary>
    internal static class ComponentTypeIds
    {
        private static int _next = -1;

        internal static int Allocate() => Interlocked.Increment(ref _next);
    }

    /// <summary>
    /// Dense id for one closed component type, assigned once on first use.
    /// </summary>
    /// <remarks>
    /// Resolving a storage from <c>typeof(T)</c> costs a Dictionary probe on every component
    /// operation — a virtual RuntimeType.GetHashCode, a bucket walk and a virtual Equals —
    /// none of which varies with the entity. Reading a static field of a closed generic and
    /// indexing an array does the same job with no hashing and no virtual dispatch.
    /// </remarks>
    internal static class ComponentTypeId<T> where T : unmanaged, IComponent
    {
        internal static readonly int Value = ComponentTypeIds.Allocate();
    }

    public interface IComponentStorage : IDisposable
    {
        bool Contains(int entityIndex);
        bool Remove(int entityIndex);
        void Clear();
        int Count { get; }
        IReadOnlyList<int> GetEntityIndices();

        /// <summary>
        /// Bytes of native memory held by this storage.
        /// </summary>
        /// <remarks>
        /// Component data lives in NativeArrays, which the managed GC does not see at all —
        /// GC.GetTotalMemory reports none of it. Any per-entity memory figure derived from GC
        /// statistics alone is therefore measuring managed overhead, not the storage.
        /// </remarks>
        long AllocatedBytes { get; }

        /// <summary>
        /// Blocks until every scheduled job reading or writing this storage has finished.
        /// </summary>
        /// <remarks>
        /// Jobs capture raw pointers into this storage's native arrays. A structural change
        /// reallocates or reorders those arrays, so it must not happen while a job is still
        /// running — the job would keep writing into freed or shuffled memory, and because
        /// the pointers are marked [NativeDisableUnsafePtrRestriction] the Job Safety System
        /// cannot catch it.
        /// </remarks>
        void CompletePendingJobs();
    }

    public class ComponentStorage<T> : IComponentStorage, IBoxedComponentAccess, IBatchRemovableStorage where T : unmanaged, IComponent
    {
        private SparseSet<T> _sparseSet;
        private JobHandle _pendingJobs;
        // Cheaper than asking the job system whether a default handle is complete on every
        // Get/Set; set by AddDependency, cleared by CompletePendingJobs.
        private bool _hasPendingJobs;

        public int Count => _sparseSet.Count;

        /// <summary>
        /// The jobs currently holding pointers into this storage, as one handle. A job that
        /// reads or writes this storage must depend on it, which is what
        /// <see cref="Jobs.EntityJobs"/> does when it schedules; two systems that each
        /// scheduled a job over the same component used to run concurrently on the same
        /// memory (ECS-01).
        /// </summary>
        public JobHandle PendingJobs => _pendingJobs;

        /// <summary>Whether a scheduled job has not been completed through this storage yet.</summary>
        public bool HasPendingJobs => _hasPendingJobs;

        // Memo of the last alignment check against another storage: the other storage and
        // the two structural versions the answer was computed for. A structural change to
        // either invalidates it; nothing else can change the dense order.
        private object _alignedOther;
        private int _alignedVersionSelf = -1, _alignedVersionOther = -1;
        private bool _aligned;

        /// <summary>
        /// True when this storage and <paramref name="other"/> hold exactly the same entities
        /// in the same dense order, so index i refers to the same entity in both. Computed by
        /// comparing the dense entity lists once per structural version of the pair.
        /// </summary>
        internal bool IsAlignedWith<TOther>(ComponentStorage<TOther> other) where TOther : unmanaged, IComponent
        {
            ref var mine = ref _sparseSet;
            ref var theirs = ref other._sparseSet;
            if (ReferenceEquals(_alignedOther, other) && _alignedVersionSelf == mine.StructuralVersion && _alignedVersionOther == theirs.StructuralVersion)
                return _aligned;

            bool aligned = mine.Count == theirs.Count;
            if (aligned && mine.Count > 0)
            {
                unsafe
                {
                    aligned = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.MemCmp(mine.GetDenseEntityReadOnlyPtr(), theirs.GetDenseEntityReadOnlyPtr(), (long)mine.Count * sizeof(int)) == 0;
                }
            }
            _alignedOther = other;
            _alignedVersionSelf = mine.StructuralVersion;
            _alignedVersionOther = theirs.StructuralVersion;
            _aligned = aligned;
            return aligned;
        }

        /// <summary>
        /// Records a job that holds pointers into this storage, so that a later structural
        /// change or synchronous access can wait for it. Combined with any handle already
        /// registered.
        /// </summary>
        public void AddDependency(JobHandle handle)
        {
            // The first pending handle needs no combine (a native call).
            _pendingJobs = _hasPendingJobs ? JobHandle.CombineDependencies(_pendingJobs, handle) : handle;
            _hasPendingJobs = true;
        }

        /// <summary>
        /// The sparse set without completing pending jobs: for a scheduler that has already
        /// taken <see cref="PendingJobs"/> as its dependency and must not turn scheduling into
        /// a synchronous wait. Everything else goes through <see cref="GetSparseSet"/>.
        /// </summary>
        internal ref SparseSet<T> GetSparseSetForSchedule()
        {
            return ref _sparseSet;
        }

        /// <summary>
        /// Bytes of native memory this storage currently holds (sparse + dense + component
        /// data), based on allocated capacity rather than live count.
        /// </summary>
        public long AllocatedBytes => _sparseSet.AllocatedBytes;

        /// <inheritdoc/>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void CompletePendingJobs()
        {
            if (!_hasPendingJobs) return;
            // The flag is cleared only after Complete returned: cleared first, a Complete that
            // threw would leave the handle pending while every later access skipped the wait.
            _pendingJobs.Complete();
            _pendingJobs = default;
            _hasPendingJobs = false;
        }

        public ComponentStorage(int sparseCapacity = 1024, int denseCapacity = 256)
        {
            _sparseSet = new SparseSet<T>(sparseCapacity, denseCapacity, Allocator.Persistent);
        }

        /// <remarks>
        /// The index is not checked against any entity table (it may name a destroyed entity), so
        /// an append marks the members unverified; see <see cref="EnsureKnownExactAndAllLive"/>.
        /// <see cref="EntityManager.AddComponent{T}(Entity, T)"/> checks the entity and adds
        /// through <see cref="AddLive"/> instead.
        /// </remarks>
        public void Add(int entityIndex, T component)
        {
            CompletePendingJobs();
            _sparseSet.Add(entityIndex, component);
        }

        /// <summary>
        /// <see cref="Add"/> for an entity the caller has just checked is live: the members stay as
        /// verified as they were.
        /// </summary>
        internal void AddLive(int entityIndex, T component)
        {
            CompletePendingJobs();
            _sparseSet.AddTrusted(entityIndex, component);
        }

        public bool Remove(int entityIndex)
        {
            // Membership first. DestroyEntity calls Remove on every storage, and completing
            // first made destroying ANY entity wait for every storage's jobs — a main-thread
            // sync point on jobs over components the entity does not even have (M02-05).
            // Reading the sparse array while a job runs is safe: jobs write component data
            // only, never membership, which changes on the main thread alone.
            if (!_sparseSet.Contains(entityIndex))
                return false;
            CompletePendingJobs();
            return _sparseSet.Remove(entityIndex);
        }

        public bool Contains(int entityIndex)
        {
            return _sparseSet.Contains(entityIndex);
        }

        /// <summary>
        /// Adds or overwrites the component of every live handle (the others skipped), in one job
        /// sync and one structural change; see <see cref="SparseSet{T}.AddBatch"/>. Waits for
        /// pending jobs first, as <see cref="Add"/> does.
        /// </summary>
        internal unsafe void AddBatch(Entity* handles, int count, int* versions, byte* active, int entityLength, T* values, T single)
        {
            CompletePendingJobs();
            _sparseSet.AddBatch(handles, count, versions, active, entityLength, values, single);
        }

        /// <summary>
        /// Gives each just-created entity in <paramref name="handles"/> its value from
        /// <paramref name="values"/>; see <see cref="SparseSet{T}.AddBatchCreated"/>. Waits for
        /// pending jobs first, as <see cref="Add"/> does.
        /// </summary>
        internal unsafe void AddBatchCreated(Entity* handles, int count, int entityLength, T* values)
        {
            CompletePendingJobs();
            _sparseSet.AddBatchCreated(handles, count, entityLength, values);
        }

        /// <summary>
        /// Adds or overwrites <paramref name="single"/> for every live index among
        /// <paramref name="members"/>; see <see cref="SparseSet{T}.AddBatchToMembers"/>. Waits for
        /// pending jobs first, as <see cref="Add"/> does.
        /// </summary>
        internal unsafe void AddBatchToMembers(int* members, int count, byte* active, int entityLength, T single)
        {
            CompletePendingJobs();
            _sparseSet.AddBatchToMembers(members, count, active, entityLength, single);
        }

        // What the by-component batches need to know: every member is a live entity of the owning
        // EntityManager, and the sparse array is the exact inverse of the dense one. That holds by
        // construction unless the set's "unverified" flag is up (SparseSet.MembershipUnverified):
        // - a new storage is empty;
        // - EntityManager adds only entities it has just checked or created (AddLive, the batch
        //   kernels, CopyMembershipFrom from a source known to be sound), and removals keep both;
        // - an entity is retired only after (DestroyEntity) or together with (RetireIndices, which
        //   marks every storage unverified if the removal throws part-way) its removal from every
        //   storage, and Clear (which RestoreState starts with) empties every storage before it
        //   clears the active flags;
        // - everything else that can change the members raises the flag: an add by bare index
        //   (Add, so the inspector, the reactive wrapper and RestoreComponentBoxed), and any public
        //   route to the set's internals (GetSparseSet, the writable pointers and slices, the set's
        //   own Add and AddRange).
        // A full check that passes lowers it. Its count is read by a test, through reflection.
        private int _fullChecks;

        /// <summary>Whether every member is known, without reading them, to be live and the sparse array exact.</summary>
        internal bool IsKnownExactAndAllLive() => !_sparseSet.MembershipUnverified;

        /// <summary>Records that the members may no longer be sound, until the next full check.</summary>
        internal void MarkMembershipUnverified() => _sparseSet.MarkMembershipUnverified();

        void IBatchRemovableStorage.MarkMembershipUnverified() => MarkMembershipUnverified();

        /// <summary>
        /// Whether every member is live in <paramref name="active"/> and the sparse array is exact:
        /// known when the members are verified, otherwise by reading the arrays once (and, when they
        /// pass, verified until something raises the flag again). Reading membership while jobs run
        /// is safe: jobs write component data only.
        /// </summary>
        internal unsafe bool EnsureKnownExactAndAllLive(byte* active, int entityLength)
        {
            if (IsKnownExactAndAllLive()) return true;
            _fullChecks++;
            if (!_sparseSet.IsExactAndAllLive(active, entityLength)) return false;
            _sparseSet.MarkMembershipVerified();
            return true;
        }

        /// <summary>
        /// Gives this empty storage exactly <paramref name="source"/>'s members, in its dense order,
        /// each holding <paramref name="value"/>, by block copies; see
        /// <see cref="SparseSet{T}.CopyMembershipFrom"/> for what the caller must have established.
        /// Waits for this storage's pending jobs first.
        /// </summary>
        internal void CopyMembershipFrom<TSource>(ComponentStorage<TSource> source, T value) where TSource : unmanaged, IComponent
        {
            CompletePendingJobs();
            _sparseSet.CopyMembershipFrom(ref source._sparseSet, value);
        }

        /// <summary>Removes every member of a storage whose sparse array is known to be exact; see <see cref="SparseSet{T}.ClearExact"/>.</summary>
        internal void ClearExact()
        {
            CompletePendingJobs();
            _sparseSet.ClearExact();
        }

        /// <summary>
        /// Removes every member in one pass when every member's entity is live, and returns true;
        /// otherwise changes nothing and returns false. Waits for pending jobs first.
        /// </summary>
        internal unsafe bool ClearIfAllLive(byte* active, int entityLength)
        {
            CompletePendingJobs();
            return _sparseSet.ClearIfAllLive(active, entityLength);
        }

        /// <summary>
        /// Removes every member among <paramref name="indices"/>, in one job sync and one
        /// structural change; see <see cref="SparseSet{T}.RemoveBatch"/>. Membership is checked
        /// first, so a batch none of whose entities is here does not wait for this storage's
        /// jobs, the rule <see cref="Remove"/> keeps (M02-05).
        /// </summary>
        internal unsafe int RemoveBatch(int* indices, int count)
        {
            int first = _sparseSet.FirstMember(indices, count);
            if (first < 0) return 0;
            CompletePendingJobs();
            return _sparseSet.RemoveBatch(indices + first, count - first);
        }

        unsafe int IBatchRemovableStorage.RemoveBatch(int* indices, int count) => RemoveBatch(indices, count);

        unsafe void IBatchRemovableStorage.CompleteJobsIfAnyMember(int* indices, int count)
        {
            if (_hasPendingJobs && _sparseSet.FirstMember(indices, count) >= 0) CompletePendingJobs();
        }

        // Synchronous access is the boundary between the main thread and the jobs that hold
        // pointers into this storage: a Get that ran while a job was still writing returned
        // whatever the race left, and a Set could be overwritten by the job a moment later.
        // Each of these completes the pending jobs first (a no-op when there are none).

        public T Get(int entityIndex)
        {
            CompletePendingJobs();
            return _sparseSet.Get(entityIndex);
        }

        public ref T GetRef(int entityIndex)
        {
            CompletePendingJobs();
            return ref _sparseSet.GetRef(entityIndex);
        }

        public bool TryGet(int entityIndex, out T component)
        {
            CompletePendingJobs();
            return _sparseSet.TryGet(entityIndex, out component);
        }

        public void Set(int entityIndex, T component)
        {
            CompletePendingJobs();
            _sparseSet.Set(entityIndex, component);
        }

        /// <summary>
        /// The sparse set for main-thread iteration (queries). Completes pending jobs first;
        /// a scheduler uses <see cref="GetSparseSetForSchedule"/> instead.
        /// </summary>
        /// <remarks>
        /// The set is handed out writable (and can be copied), so its members are marked
        /// unverified: the next by-component batch over this storage reads them once before it
        /// trusts them again. Strada's own queries use <see cref="GetSparseSetForRead"/>.
        /// </remarks>
        public ref SparseSet<T> GetSparseSet()
        {
            CompletePendingJobs();
            _sparseSet.MarkMembershipUnverified();
            return ref _sparseSet;
        }

        /// <summary>
        /// <see cref="GetSparseSet"/> for a caller that only reads membership (it may write
        /// component data), so the members stay as verified as they were.
        /// </summary>
        internal ref SparseSet<T> GetSparseSetForRead()
        {
            CompletePendingJobs();
            return ref _sparseSet;
        }

        /// <inheritdoc/>
        object IBoxedComponentAccess.GetBoxed(int entityIndex)
        {
            CompletePendingJobs();
            return _sparseSet.Get(entityIndex);
        }

        /// <inheritdoc/>
        void IBoxedComponentAccess.SetBoxed(int entityIndex, object value)
        {
            CompletePendingJobs();
            _sparseSet.Set(entityIndex, (T)value);
        }

        /// <inheritdoc/>
        bool IBoxedComponentAccess.AcceptsBoxed(object value) => value is T;

        /// <inheritdoc/>
        void IBoxedComponentAccess.RestoreBoxed(int entityIndex, object value)
        {
            var typed = (T)value;
            // Both branches go through the synchronising accessors: a restore must not race a
            // job that still writes this storage.
            if (_sparseSet.Contains(entityIndex))
                Set(entityIndex, typed);
            else
                Add(entityIndex, typed);
        }

        public IReadOnlyList<int> GetEntityIndices()
        {
            var indices = new List<int>(_sparseSet.Count);
            GetEntityIndices(indices);
            return indices;
        }

        /// <summary>
        /// Non-allocating overload that fills the provided list with entity indices.
        /// The list will be cleared before filling.
        /// </summary>
        public void GetEntityIndices(List<int> outputList)
        {
            outputList.Clear();
            unsafe
            {
                int* densePtr = _sparseSet.GetDenseEntityReadOnlyPtr();
                int count = _sparseSet.Count;
                for (int i = 0; i < count; i++)
                {
                    outputList.Add(densePtr[i]);
                }
            }
        }

        /// <summary>
        /// Copies entity indices to the provided array.
        /// Returns the number of indices copied.
        /// </summary>
        public int GetEntityIndices(int[] outputArray, int startIndex = 0)
        {
            int count = _sparseSet.Count;
            int copyCount = Math.Min(count, outputArray.Length - startIndex);
            unsafe
            {
                int* densePtr = _sparseSet.GetDenseEntityReadOnlyPtr();
                for (int i = 0; i < copyCount; i++)
                {
                    outputArray[startIndex + i] = densePtr[i];
                }
            }
            return copyCount;
        }

        public void Clear()
        {
            CompletePendingJobs();
            _sparseSet.Clear();
        }

        public void Dispose()
        {
            CompletePendingJobs();
            _sparseSet.Dispose();
        }
    }

    public class ComponentStore : IDisposable
    {
        private readonly Dictionary<Type, IComponentStorage> _storages;

        /// <summary>
        /// The same storages as <see cref="_storages"/>, indexed by <see cref="ComponentTypeId{T}"/>.
        /// </summary>
        /// <remarks>
        /// Pure cache: the Dictionary stays the source of truth for the Type-keyed APIs and
        /// for enumeration. Every component operation goes through storage resolution, so
        /// this turns the per-operation cost from a Type hash plus bucket probe into one
        /// array index.
        /// </remarks>
        private IComponentStorage[] _storagesById;
        private readonly int _defaultSparseCapacity;
        private readonly int _defaultDenseCapacity;

        public ComponentStore(int defaultSparseCapacity = 1024, int defaultDenseCapacity = 256)
        {
            _storages = new Dictionary<Type, IComponentStorage>();
            _storagesById = new IComponentStorage[32];
            _defaultSparseCapacity = defaultSparseCapacity;
            _defaultDenseCapacity = defaultDenseCapacity;
        }

        public ComponentStorage<T> GetOrCreateStorage<T>() where T : unmanaged, IComponent
        {
            int id = ComponentTypeId<T>.Value;
            var byId = _storagesById;
            if ((uint)id < (uint)byId.Length)
            {
                var cached = byId[id];
                if (cached != null) return (ComponentStorage<T>)cached;
            }

            return CreateAndCacheStorage<T>(id);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private ComponentStorage<T> CreateAndCacheStorage<T>(int id) where T : unmanaged, IComponent
        {
            Type type = typeof(T);
            if (!_storages.TryGetValue(type, out var storage))
            {
                storage = new ComponentStorage<T>(_defaultSparseCapacity, _defaultDenseCapacity);
                _storages[type] = storage;
            }

            CacheById(id, storage);
            return (ComponentStorage<T>)storage;
        }

        private void CacheById(int id, IComponentStorage storage)
        {
            if (id >= _storagesById.Length)
            {
                int newLength = _storagesById.Length;
                while (newLength <= id) newLength *= 2;
                Array.Resize(ref _storagesById, newLength);
            }
            _storagesById[id] = storage;
        }

        public bool HasStorage<T>() where T : unmanaged, IComponent
        {
            return _storages.ContainsKey(typeof(T));
        }

        /// <summary>
        /// Returns the storage for <typeparamref name="T"/>, or null if none exists yet,
        /// WITHOUT creating one.
        /// </summary>
        /// <remarks>
        /// Read-only paths must use this. GetOrCreateStorage allocates three persistent
        /// NativeArrays (~5 KB) that are never freed, so merely asking "does this entity have
        /// component T?" for a type nobody ever added used to permanently allocate a storage
        /// for it — and every such phantom storage is then walked on every DestroyEntity and
        /// shows up in every editor snapshot.
        /// </remarks>
        public ComponentStorage<T> TryGetStorage<T>() where T : unmanaged, IComponent
        {
            int id = ComponentTypeId<T>.Value;
            var byId = _storagesById;
            if ((uint)id < (uint)byId.Length)
            {
                var cached = byId[id];
                if (cached != null) return (ComponentStorage<T>)cached;
            }

            if (!_storages.TryGetValue(typeof(T), out var storage))
                return null;

            CacheById(id, storage);
            return (ComponentStorage<T>)storage;
        }

        /// <summary>
        /// Total native memory held across every component storage in this store.
        /// </summary>
        public long AllocatedBytes
        {
            get
            {
                long total = 0;
                foreach (var storage in _storages.Values)
                    total += storage.AllocatedBytes;
                return total;
            }
        }

        public void RemoveEntity(int entityIndex)
        {
            foreach (var storage in _storages.Values)
            {
                storage.Remove(entityIndex);
            }
        }

        /// <summary>
        /// <see cref="RemoveEntity"/> for many entities: each storage is walked once, waits for its
        /// jobs only when one of the entities is in it, and changes structurally once. A caller
        /// that must not change anything when a completion fails runs <see cref="CompleteJobsOf"/> first.
        /// </summary>
        internal unsafe void RemoveEntities(int* indices, int count)
        {
            foreach (var storage in _storages.Values)
            {
                if (storage.Count == 0) continue;
                if (storage is IBatchRemovableStorage batch)
                {
                    batch.RemoveBatch(indices, count);
                    continue;
                }
                for (int i = 0; i < count; i++) storage.Remove(indices[i]);
            }
        }

        /// <summary>
        /// Completes the pending jobs of every storage that holds one of <paramref name="indices"/>,
        /// and of no other, the rule a single <see cref="RemoveEntity"/> keeps (M02-05).
        /// </summary>
        internal unsafe void CompleteJobsOf(int* indices, int count)
        {
            foreach (var storage in _storages.Values)
            {
                if (storage.Count == 0) continue;
                if (storage is IBatchRemovableStorage batch)
                {
                    batch.CompleteJobsIfAnyMember(indices, count);
                    continue;
                }
                for (int i = 0; i < count; i++)
                {
                    if (indices[i] < 0 || !storage.Contains(indices[i])) continue;
                    storage.CompletePendingJobs();
                    break;
                }
            }
        }

        public void Clear()
        {
            foreach (var storage in _storages.Values)
            {
                storage.Clear();
            }
        }

        /// <summary>Marks every storage's members unverified; see <see cref="ComponentStorage{T}.EnsureKnownExactAndAllLive"/>.</summary>
        internal void MarkAllMembershipUnverified()
        {
            foreach (var storage in _storages.Values)
                if (storage is IBatchRemovableStorage batch) batch.MarkMembershipUnverified();
        }

        public void Dispose()
        {
            foreach (var storage in _storages.Values)
            {
                storage.Dispose();
            }
            _storages.Clear();

            // The id cache holds a second reference to every storage; leaving it populated
            // would keep handing out disposed storages after the store is torn down.
            Array.Clear(_storagesById, 0, _storagesById.Length);
        }

        public IEnumerable<Type> GetComponentTypes()
        {
            return _storages.Keys;
        }

        public int GetEntityComponentCount(int entityIndex)
        {
            int count = 0;
            foreach (var storage in _storages.Values)
            {
                if (storage.Contains(entityIndex))
                    count++;
            }
            return count;
        }

        public bool HasComponent(int entityIndex, Type componentType)
        {
            return _storages.TryGetValue(componentType, out var storage) && storage.Contains(entityIndex);
        }

        public object GetComponentBoxed(int entityIndex, Type componentType)
        {
            if (!_storages.TryGetValue(componentType, out var storage))
                return null;
            if (!(storage is IBoxedComponentAccess boxed))
                return null;

            try
            {
                return boxed.GetBoxed(entityIndex);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Strada] Failed to get component {componentType.Name} for entity {entityIndex}: {e.Message}");
                return null;
            }
        }

        public void SetComponentBoxed(int entityIndex, Type componentType, object value)
        {
            if (!_storages.TryGetValue(componentType, out var storage))
                return;
            if (!(storage is IBoxedComponentAccess boxed))
                return;

            try
            {
                boxed.SetBoxed(entityIndex, value);
            }
            catch (Exception e)
            {
                UnityEngine.Debug.LogWarning($"[Strada] Failed to set component {componentType.Name} for entity {entityIndex}: {e.Message}");
            }
        }

        /// <summary>
        /// Checks that <paramref name="value"/> could be restored as a <paramref name="componentType"/>
        /// component, without touching the store. Null when it can; otherwise the reason.
        /// </summary>
        public string ValidateRestoreComponentBoxed(Type componentType, object value)
        {
            if (componentType == null) return "component type is null";
            if (value == null) return $"{componentType.Name}: value is null";
            if (_storages.TryGetValue(componentType, out var storage))
            {
                if (!(storage is IBoxedComponentAccess boxed)) return $"{componentType.Name}: storage does not support boxed access";
                if (!boxed.AcceptsBoxed(value)) return $"{componentType.Name}: value is a {value.GetType().Name}";
                return null;
            }
            // IsValueType is not "unmanaged": a struct with a string field satisfies the
            // first and would blow up inside the native sparse set.
            if (!componentType.IsValueType || !typeof(IComponent).IsAssignableFrom(componentType)
                || !UnsafeUtility.IsUnmanaged(componentType))
                return $"{componentType.Name}: not an unmanaged IComponent";
            if (!componentType.IsInstanceOfType(value))
                return $"{componentType.Name}: value is a {value.GetType().Name}";
            return null;
        }

        /// <summary>
        /// Writes a boxed component onto an entity for a restore: adds the component when the
        /// entity does not hold it, overwrites it when it does, and creates the storage when
        /// the type has none yet. <see cref="SetComponentBoxed"/> could only overwrite, so a
        /// snapshot restored after <see cref="EntityManager.RestoreState"/> (which clears every
        /// storage) threw for every component, the wrapper turned the throw into a warning, and
        /// the entity came back with no components at all (EDX-01). Returns false with the
        /// reason instead of logging and continuing.
        /// </summary>
        public bool RestoreComponentBoxed(int entityIndex, Type componentType, object value, out string error)
        {
            error = ValidateRestoreComponentBoxed(componentType, value);
            if (error != null) return false;

            if (!_storages.TryGetValue(componentType, out var storage))
            {
                try
                {
                    // The generic GetOrCreateStorage<T> is the only place a storage is made;
                    // a snapshot names its types as System.Type, so go through it by reflection.
                    var create = typeof(ComponentStore).GetMethod(nameof(GetOrCreateStorage)).MakeGenericMethod(componentType);
                    storage = (IComponentStorage)create.Invoke(this, null);
                }
                catch (Exception e)
                {
                    error = $"{componentType.Name}: could not create storage: {(e.InnerException ?? e).Message}";
                    return false;
                }
            }

            try
            {
                ((IBoxedComponentAccess)storage).RestoreBoxed(entityIndex, value);
                return true;
            }
            catch (Exception e)
            {
                error = $"{componentType.Name} on entity {entityIndex}: {e.Message}";
                return false;
            }
        }
    }
}
