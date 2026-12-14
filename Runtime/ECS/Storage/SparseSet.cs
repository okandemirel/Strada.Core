using System;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;

namespace Strada.Core.ECS.Storage
{
    public unsafe struct SparseSet<T> : IDisposable where T : unmanaged
    {
        private NativeArray<int> _sparse;
        private NativeArray<int> _dense;
        private NativeArray<T> _data;
        private int _count;
        private Allocator _allocator;
        // Bumped by every operation that can reallocate the native arrays or reorder the
        // dense arrays. Queries hoist raw pointers into their loop, so a structural change
        // from inside a ForEach callback leaves those pointers dangling; the guard turns
        // that silent heap corruption into a thrown exception in Editor/Development builds.
        private int _structuralVersion;
        // Ownership sentinel, mirroring EntityCommandBuffer. NativeArray.Dispose() clears the
        // buffer pointer only on the instance it is called on, so a second Dispose() of the
        // same set — a storage torn down twice, say — would sail past an IsCreated check made
        // on a stale copy and free the same three allocations again.
        private byte _isCreated;
        // Nonzero when something that cannot vouch for the members may have changed them since a
        // full check last proved them sound (EntityManager's batches): an add by bare index (the
        // entity may be dead), or a writable pointer or slice into the dense or sparse array (raw
        // writes can do anything). Every other operation keeps a sound set sound: removals,
        // and the adds EntityManager makes for entities it has just checked or created. See
        // ComponentStorage.EnsureKnownExactAndAllLive.
        private byte _unverified;

        public int StructuralVersion => _structuralVersion;

        /// <summary>
        /// True when an add by bare index or a writable pointer may have changed the members since
        /// <see cref="MarkMembershipVerified"/>; see <see cref="ComponentStorage{T}.EnsureKnownExactAndAllLive"/>.
        /// </summary>
        internal bool MembershipUnverified => _unverified != 0;

        /// <summary>Records that a full check has just proved every member sound.</summary>
        internal void MarkMembershipVerified() => _unverified = 0;

        /// <summary>Records that the members may no longer be sound, until the next full check.</summary>
        internal void MarkMembershipUnverified() => _unverified = 1;

        /// <summary>
        /// Native bytes held by the three backing arrays, by allocated capacity.
        /// </summary>
        public long AllocatedBytes =>
            (long)_sparse.Length * sizeof(int)
            + (long)_dense.Length * sizeof(int)
            + (long)_data.Length * UnsafeUtility.SizeOf<T>();

        public int Count => _count;
        public int Capacity => _dense.Length;
        public int SparseCapacity => _sparse.Length;
        public bool IsCreated => _sparse.IsCreated;

        public SparseSet(int sparseCapacity, int denseCapacity, Allocator allocator)
        {
            // The same ceilings EnsureSparseCapacity/EnsureDenseCapacity enforce on growth.
            // Without them the constructor is a documented-cap bypass: a set could be born
            // larger than growing to that size is allowed to make it.
            if (sparseCapacity < 0 || sparseCapacity > MaxSparseCapacity)
                throw new ArgumentOutOfRangeException(nameof(sparseCapacity),
                    $"Sparse capacity must be in [0, {MaxSparseCapacity}] (got {sparseCapacity}).");
            if (denseCapacity < 0 || denseCapacity > MaxDenseCapacity)
                throw new ArgumentOutOfRangeException(nameof(denseCapacity),
                    $"Dense capacity must be in [0, {MaxDenseCapacity}] (got {denseCapacity}).");

            _allocator = allocator;
            _count = 0;
            _structuralVersion = 0;
            _isCreated = 1;
            _unverified = 0;

            // Allocate into locals and free what already succeeded if a later allocation
            // throws. Assigning the fields one at a time would leave a half-built set whose
            // earlier Persistent allocations no caller has a reference to any more.
            var sparse = new NativeArray<int>(sparseCapacity, allocator);
            NativeArray<int> dense;
            NativeArray<T> data;
            try
            {
                dense = new NativeArray<int>(denseCapacity, allocator);
            }
            catch
            {
                sparse.Dispose();
                throw;
            }
            try
            {
                data = new NativeArray<T>(denseCapacity, allocator);
            }
            catch
            {
                sparse.Dispose();
                dense.Dispose();
                throw;
            }

            _sparse = sparse;
            _dense = dense;
            _data = data;

            // Widen before multiplying: `sparseCapacity * sizeof(int)` is an int expression,
            // so at large capacities it overflows negative and reaches memset as a huge
            // unsigned byte count.
            UnsafeUtility.MemSet(_sparse.GetUnsafePtr(), 0xFF, (long)sparseCapacity * sizeof(int));
        }

        /// <remarks>
        /// The index is not checked against any entity table, so an append marks the members
        /// unverified (see <see cref="MembershipUnverified"/>); EntityManager adds through
        /// <see cref="AddTrusted"/> after checking the entity itself.
        /// </remarks>
        public void Add(int entityIndex, T component)
        {
            if (AddCore(entityIndex, component)) _unverified = 1;
        }

        /// <summary>
        /// <see cref="Add"/> for a caller that has checked the entity is live, so the members stay
        /// as verified as they were.
        /// </summary>
        internal void AddTrusted(int entityIndex, T component) => AddCore(entityIndex, component);

        /// <summary>Add or overwrite; true when the index was appended.</summary>
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        private bool AddCore(int entityIndex, T component)
        {
            if (entityIndex < 0)
                throw new ArgumentOutOfRangeException(nameof(entityIndex),
                    $"Entity index must be non-negative (got {entityIndex}).");

            EnsureSparseCapacity(entityIndex + 1);

            if (_sparse[entityIndex] >= 0)
            {
                _data[_sparse[entityIndex]] = component;
                return false;
            }

            EnsureDenseCapacity(_count + 1);

            _structuralVersion++;
            _dense[_count] = entityIndex;
            _data[_count] = component;
            _sparse[entityIndex] = _count;
            _count++;
            return true;
        }

        public bool Remove(int entityIndex)
        {
            if ((uint)entityIndex >= (uint)_sparse.Length || _sparse[entityIndex] < 0)
                return false;

            int denseIndex = _sparse[entityIndex];

            // GetRef and TryGet both reject a dense index at or past the live region; Remove
            // is the method that writes, so it has to reject it too. A sparse entry pointing
            // into the dead region would otherwise make the swap-and-pop below clobber
            // memory past _count, or read _dense[-1]/_data[-1] when the set is empty.
            if (denseIndex >= _count)
                return false;

            _structuralVersion++;

            int lastIndex = _count - 1;

            if (denseIndex != lastIndex)
            {
                int lastEntityIndex = _dense[lastIndex];
                _dense[denseIndex] = lastEntityIndex;
                _data[denseIndex] = _data[lastIndex];
                _sparse[lastEntityIndex] = denseIndex;
            }

            _sparse[entityIndex] = -1;
            _count--;
            return true;
        }

        public bool Contains(int entityIndex)
        {
            return (uint)entityIndex < (uint)_sparse.Length && _sparse[entityIndex] >= 0;
        }

        public T Get(int entityIndex)
        {
            if ((uint)entityIndex >= (uint)_sparse.Length || _sparse[entityIndex] < 0)
                throw new InvalidOperationException($"Entity {entityIndex} does not exist in sparse set");
            return _data[_sparse[entityIndex]];
        }

        public ref T GetRef(int entityIndex)
        {
            if (entityIndex < 0 || entityIndex >= _sparse.Length)
                throw new ArgumentOutOfRangeException(nameof(entityIndex), $"Entity index {entityIndex} is out of range [0, {_sparse.Length})");

            int denseIndex = _sparse[entityIndex];
            if (denseIndex < 0 || denseIndex >= _count)
                throw new InvalidOperationException($"Entity {entityIndex} does not exist in sparse set");

            return ref ((T*)_data.GetUnsafePtr())[denseIndex];
        }

        public bool TryGet(int entityIndex, out T component)
        {
            if ((uint)entityIndex < (uint)_sparse.Length)
            {
                int denseIndex = _sparse[entityIndex];
                if (denseIndex >= 0 && denseIndex < _count)
                {
                    component = _data[denseIndex];
                    return true;
                }
            }

            component = default;
            return false;
        }

        public void Set(int entityIndex, T component)
        {
            if ((uint)entityIndex >= (uint)_sparse.Length || _sparse[entityIndex] < 0)
                throw new InvalidOperationException($"Entity {entityIndex} does not exist in sparse set");
            _data[_sparse[entityIndex]] = component;
        }

        // The writable membership accessors (the dense entity array, the sparse array, the entity
        // slice) mark the members unverified: what is written through them is not seen. The
        // read-only ones are a promise not to write, and are what Strada's own queries and jobs use.
        // Component data is not membership, so its accessors mark nothing.

        /// <summary>Writable pointer to the dense entity indices. Marks the members unverified; a reader uses <see cref="GetDenseEntityReadOnlyPtr"/>.</summary>
        public int* GetDenseEntityPtr()
        {
            _unverified = 1;
            return (int*)_dense.GetUnsafePtr();
        }

        public T* GetDataPtr() => (T*)_data.GetUnsafePtr();
        public int* GetDenseEntityReadOnlyPtr() => (int*)_dense.GetUnsafeReadOnlyPtr();
        public T* GetDataReadOnlyPtr() => (T*)_data.GetUnsafeReadOnlyPtr();

        /// <summary>Writable pointer to the sparse array. Marks the members unverified; a reader uses <see cref="GetSparseReadOnlyPtr"/>.</summary>
        public int* GetSparsePtr()
        {
            _unverified = 1;
            return (int*)_sparse.GetUnsafePtr();
        }

        /// <summary>The sparse array (entity index to dense index, -1 for a non-member), for reading only.</summary>
        public int* GetSparseReadOnlyPtr() => (int*)_sparse.GetUnsafeReadOnlyPtr();

        /// <summary>
        /// Dense index of <paramref name="entityIndex"/>, or -1 if this set does not hold it.
        /// </summary>
        /// <remarks>
        /// Queries add the returned index to a raw <c>T*</c> and hand the caller a ref to the
        /// result, testing only for -1. So the upper bound is checked here rather than there:
        /// a sparse entry that survived past a swap-remove would otherwise resolve to a live
        /// pointer into the dead region and become an out-of-range write for the caller.
        /// </remarks>
        public int GetDenseIndex(int entityIndex)
        {
            if ((uint)entityIndex >= (uint)_sparse.Length) return -1;
            int denseIndex = _sparse[entityIndex];
            return denseIndex < _count ? denseIndex : -1;
        }

        public NativeSlice<T> GetDataSlice() => new NativeSlice<T>(_data, 0, _count);
        /// <summary>The dense entity indices as a writable slice. Marks the members unverified, as <see cref="GetDenseEntityPtr"/> does.</summary>
        public NativeSlice<int> GetEntitySlice()
        {
            _unverified = 1;
            return new NativeSlice<int>(_dense, 0, _count);
        }

        public void Reserve(int capacity)
        {
            EnsureDenseCapacity(capacity);
            EnsureSparseCapacity(capacity);
        }

        public void AddRange(NativeArray<int> entityIndices, NativeArray<T> components)
        {
            int addCount = entityIndices.Length;

            // The loop below reads components[i] for every entity index, and both arrays are
            // indexed unchecked in release builds.
            if (components.Length < addCount)
                throw new ArgumentException(
                    $"components must hold at least {addCount} elements (got {components.Length}).",
                    nameof(components));

            // Checked in long arithmetic: an int overflow here would wrap to a negative
            // required capacity, EnsureDenseCapacity would return without growing, and the
            // adds would run off the end of the dense arrays.
            if ((long)_count + addCount > MaxDenseCapacity)
                throw new InvalidOperationException(
                    $"AddRange would grow the set to {(long)_count + addCount} elements, " +
                    $"which exceeds the maximum of {MaxDenseCapacity}.");

            EnsureDenseCapacity(_count + addCount);

            // maxEntity only ever grows, so a negative index would slip past the sparse
            // capacity check and be used as a negative offset into _sparse. Rejecting it
            // rides on the scan that has to happen anyway.
            int maxEntity = 0;
            for (int i = 0; i < addCount; i++)
            {
                int entity = entityIndices[i];
                if (entity < 0)
                    throw new ArgumentOutOfRangeException(nameof(entityIndices),
                        $"Entity index must be non-negative (got {entity} at position {i}).");
                if (entity > maxEntity) maxEntity = entity;
            }

            EnsureSparseCapacity(maxEntity + 1);

            // An append is a structural change, as in Add. Without the bump only a capacity
            // growth moved the version, so an in-capacity AddRange left ComponentStorage's
            // alignment memo valid and the aligned job paired different entities (M02-01).
            int countBefore = _count;
            for (int i = 0; i < addCount; i++)
            {
                int entityIndex = entityIndices[i];
                if (_sparse[entityIndex] >= 0)
                {
                    _data[_sparse[entityIndex]] = components[i];
                    continue;
                }

                _dense[_count] = entityIndex;
                _data[_count] = components[i];
                _sparse[entityIndex] = _count;
                _count++;
            }
            // The indices are not checked against any entity table; see Add.
            if (_count != countBefore)
            {
                _structuralVersion++;
                _unverified = 1;
            }
        }

        public void RemoveRange(NativeArray<int> entityIndices)
        {
            RemoveBatch((int*)entityIndices.GetUnsafeReadOnlyPtr(), entityIndices.Length);
        }

        /// <summary>
        /// Adds or overwrites the component of every live handle in <paramref name="handles"/>, as
        /// a run of <see cref="Add"/> calls in the same order would: the same members, dense order
        /// and values. A handle is live when its index is active in <paramref name="active"/> and
        /// its version matches <paramref name="versions"/> (both <paramref name="entityLength"/>
        /// long); the others are skipped. <paramref name="values"/> holds one value per handle, or
        /// is null to write <paramref name="single"/> everywhere. The structural version moves
        /// once, only when something was appended (plus once per array growth, as always).
        /// </summary>
        /// <remarks>
        /// The index bookkeeping runs in <see cref="BatchKernels"/>; values go in as contiguous
        /// block copies. Whatever the kernel stops at is handled here one item at a time, as
        /// <see cref="Add"/> would handle it: an overwrite, a sparse array to grow (or the ceiling
        /// to throw at, after the valid prefix was added), a full dense array to grow. The dense
        /// array is grown only for an item that is really appended, so an overwrite-only batch
        /// never grows it.
        /// </remarks>
        internal void AddBatch(Entity* handles, int n, int* versions, byte* active, int entityLength, T* values, T single)
        {
            AddRuns((int*)handles, 2, n, versions, active, entityLength, values, single);
        }

        /// <summary>
        /// <see cref="AddBatch"/> for bare entity indices, typically another storage's members:
        /// adds or overwrites <paramref name="single"/> for every index whose entity is live
        /// (active in <paramref name="active"/>), in order; the others are skipped.
        /// </summary>
        internal void AddBatchToMembers(int* members, int n, byte* active, int entityLength, T single)
        {
            AddRuns(members, 1, n, null, active, entityLength, null, single);
        }

        /// <summary>
        /// <see cref="AddBatch"/> for handles the caller has just created (so live, with no
        /// version or active check): entity i gets <c>values[i]</c>, as an <see cref="Add"/> per
        /// handle, in order, would give it. An index the set already holds (a component restored
        /// onto a retired index, say) is overwritten, as Add would overwrite it.
        /// </summary>
        internal void AddBatchCreated(Entity* handles, int n, int entityLength, T* values)
        {
            AddRuns((int*)handles, 2, n, null, null, entityLength, values, default);
        }

        // stride 2: (index, version) handles, checked against versions and active; with active
        // null, handles the caller has just created, so live without a check.
        // stride 1: bare indices, checked against active.
        private void AddRuns(int* items, int stride, int n, int* versions, byte* active, int entityLength, T* values, T single)
        {
            int before = _count;
            // A kernel call pays off over a long run. When the items alternate (every other one
            // already a member, or a dead handle where values are positional), runs are a few
            // items long and re-entering the kernel per run costs more than the plain loop; so
            // once a run comes back short, or the batch is tiny, the rest goes through the loop
            // below, which then appends as well.
            bool managed = n < MinKernelRun;
            try
            {
                int i = 0;
                while (i < n)
                {
                    int stop = i;
                    if (!managed)
                    {
                        int c0 = _count, c = c0;
                        stop = active == null
                            ? BatchKernels.AppendCreated(items, i, n,
                                (int*)_dense.GetUnsafePtr(), (int*)_sparse.GetUnsafePtr(), _sparse.Length, &c, _dense.Length)
                            : stride == 2
                            ? BatchKernels.AppendHandles(items, i, n, versions, active, entityLength,
                                (int*)_dense.GetUnsafePtr(), (int*)_sparse.GetUnsafePtr(), _sparse.Length, &c, _dense.Length, values == null ? 1 : 0)
                            : BatchKernels.AppendMembers(items, i, n, active, entityLength,
                                (int*)_dense.GetUnsafePtr(), (int*)_sparse.GetUnsafePtr(), _sparse.Length, &c, _dense.Length);
                        CheckRun(c0, c, _dense.Length);
                        if (c != c0)
                        {
                            T* target = (T*)_data.GetUnsafePtr();
                            // With values, a run has no skipped handle in it (the kernel stops at a
                            // dead one), so run position k is handle i + k.
                            if (values != null) UnsafeUtility.MemCpy(target + c0, values + i, (long)(c - c0) * sizeof(T));
                            else Fill(target + c0, single, c - c0);
                            _count = c;
                        }
                        if (stop < n && c - c0 < MinKernelRun) managed = true;
                    }

                    // What the run stopped at, one item at a time, as Add would handle it: until the
                    // next plain append (the kernel takes it), or to the end once managed.
                    int* sparse = (int*)_sparse.GetUnsafePtr();
                    int* dense = (int*)_dense.GetUnsafePtr();
                    T* data = (T*)_data.GetUnsafePtr();
                    int sparseLength = _sparse.Length, capacity = _dense.Length;
                    for (i = stop; i < n; i++)
                    {
                        int e = LiveIndex(items, stride, i, versions, active, entityLength);
                        if (e < 0) continue;
                        T value = values != null ? values[i] : single;
                        if (e >= sparseLength)
                        {
                            // Add throws here, past the ceiling: the valid prefix is already in.
                            if (e >= MaxSparseCapacity) { AddCore(e, value); continue; }
                            // Grow once for the rest of the batch, not once per item.
                            int max = BatchKernels.MaxIndex(items, stride, i, n);
                            int limit = Math.Min(entityLength, MaxSparseCapacity) - 1;
                            EnsureSparseCapacity(Math.Max(e, Math.Min(max, limit)) + 1);
                            sparse = (int*)_sparse.GetUnsafePtr();
                            sparseLength = _sparse.Length;
                        }
                        int d = sparse[e];
                        if (d >= 0)
                        {
                            CheckDenseIndex(d, _count);
                            data[d] = value;
                            continue;
                        }
                        if (_count >= capacity)
                        {
                            // Room for the rest, at most; Add's own growth (and its ceiling error)
                            // when the set is at the ceiling already.
                            long want = Math.Min((long)_count + (n - i), MaxDenseCapacity);
                            EnsureDenseCapacity((int)Math.Max(want, (long)_count + 1));
                            dense = (int*)_dense.GetUnsafePtr();
                            data = (T*)_data.GetUnsafePtr();
                            capacity = _dense.Length;
                        }
                        if (!managed) break;   // a plain append: the kernel takes it
                        int slot = _count;
                        dense[slot] = e;
                        data[slot] = value;
                        sparse[e] = slot;
                        _count = slot + 1;
                    }
                }
            }
            finally
            {
                // Also when a growth or the ceiling throws part-way: what was appended is a change.
                if (_count != before) _structuralVersion++;
            }
        }

        // Shortest kernel run worth another kernel call; see AddRuns.
        private const int MinKernelRun = 32;

        private static int LiveIndex(int* items, int stride, int i, int* versions, byte* active, int entityLength)
        {
            int index = items[stride * i];
            if (active == null) return index >= 0 ? index : -1;   // just created: live
            if (index <= 0 || index >= entityLength || active[index] != 1) return -1;
            if (stride == 2 && versions[index] != items[2 * i + 1]) return -1;
            return index;
        }

        /// <summary>Writes <paramref name="value"/> into <paramref name="count"/> slots: one store, then doubling block copies.</summary>
        private static void Fill(T* destination, T value, int count)
        {
            destination[0] = value;
            long size = sizeof(T);
            int filled = 1;
            while (filled < count)
            {
                int chunk = Math.Min(filled, count - filled);
                UnsafeUtility.MemCpy(destination + filled, destination, chunk * size);
                filled += chunk;
            }
        }

        // A kernel run must stay inside the dense array it was handed.
        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        private static void CheckRun(int before, int after, int capacity)
        {
            if (after < before || after > capacity)
                throw new IndexOutOfRangeException($"Batch run [{before}, {after}) is out of range of '{capacity}' Length.");
        }

        // A sparse entry used as a raw offset into the data array is checked where the NativeArray
        // indexer it replaces checked it: in builds with collection checks.
        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        private static void CheckDenseIndex(int denseIndex, int count)
        {
            if ((uint)denseIndex >= (uint)count)
                throw new IndexOutOfRangeException($"Index {denseIndex} is out of range of '{count}' Length.");
        }

        /// <summary>
        /// Removes every member at once when every member's entity is live (active in
        /// <paramref name="active"/>), and returns true; otherwise changes nothing and returns
        /// false. One pass, one structural change.
        /// </summary>
        internal bool ClearIfAllLive(byte* active, int entityLength)
        {
            if (_count == 0) return true;
            int cleared = BatchKernels.ClearLiveMembers((int*)_dense.GetUnsafeReadOnlyPtr(), _count, active, entityLength,
                (int*)_sparse.GetUnsafePtr(), _sparse.Length);
            if (cleared != _count) return false;
            _count = 0;
            _structuralVersion++;
            return true;
        }

        /// <summary>
        /// True when the sparse array is the exact inverse of the dense one (each member maps to
        /// its own slot, every other entry is -1) and every member is live in
        /// <paramref name="active"/>. Reads only: one pass over the sparse array, one over the members.
        /// </summary>
        internal bool IsExactAndAllLive(byte* active, int entityLength)
        {
            int* sparse = (int*)_sparse.GetUnsafeReadOnlyPtr();
            if (BatchKernels.CountNonNegative(sparse, _sparse.Length) != _count) return false;
            return _count == 0
                || BatchKernels.AllLiveAndMapped((int*)_dense.GetUnsafeReadOnlyPtr(), _count, active, entityLength, sparse, _sparse.Length) != 0;
        }

        /// <summary>
        /// Makes this set's members exactly <paramref name="source"/>'s, in its dense order, each
        /// holding <paramref name="value"/>: what an <see cref="Add"/> per source member, in order,
        /// does to an empty set. By block copies of the dense array and the whole sparse array,
        /// with no per-member work, so it requires (the caller has established it) that this set
        /// is empty with every sparse entry -1, and that the source's sparse array is the exact
        /// inverse of its dense one. One structural change.
        /// </summary>
        internal void CopyMembershipFrom<TSource>(ref SparseSet<TSource> source, T value) where TSource : unmanaged
        {
            int n = source._count;
            int sourceSparseLength = source._sparse.Length;
            if (_count != 0)
                throw new InvalidOperationException("CopyMembershipFrom needs an empty set.");
            if (n == 0) return;
            EnsureSparseCapacity(sourceSparseLength);
            EnsureDenseCapacity(n);
            // Past the copied range this set's entries are -1 already; within it, the source's
            // non-member entries are -1 too.
            UnsafeUtility.MemCpy(_sparse.GetUnsafePtr(), source._sparse.GetUnsafeReadOnlyPtr(), (long)sourceSparseLength * sizeof(int));
            UnsafeUtility.MemCpy(_dense.GetUnsafePtr(), source._dense.GetUnsafeReadOnlyPtr(), (long)n * sizeof(int));
            Fill((T*)_data.GetUnsafePtr(), value, n);
            _count = n;
            _structuralVersion++;
        }

        /// <summary>
        /// Removes every member, given (the caller has established it) that the sparse array is
        /// the exact inverse of the dense one: when the members are a large share of the sparse
        /// array, the whole array is reset in one fill instead of entry by entry. One structural change.
        /// </summary>
        internal void ClearExact()
        {
            int sparseLength = _sparse.Length;
            if (sparseLength <= 4L * _count)
                UnsafeUtility.MemSet(_sparse.GetUnsafePtr(), 0xFF, (long)sparseLength * sizeof(int));
            else
                BatchKernels.ResetMembers((int*)_dense.GetUnsafeReadOnlyPtr(), _count, (int*)_sparse.GetUnsafePtr(), sparseLength);
            _count = 0;
            _structuralVersion++;
        }

        /// <summary>Position in <paramref name="indices"/> of the first member of this set, or -1.</summary>
        internal int FirstMember(int* indices, int count)
        {
            int* sparse = (int*)_sparse.GetUnsafeReadOnlyPtr();
            int sparseLength = _sparse.Length;
            for (int i = 0; i < count; i++)
            {
                int e = indices[i];
                if ((uint)e < (uint)sparseLength && sparse[e] >= 0 && sparse[e] < _count) return i;
            }
            return -1;
        }

        /// <summary>
        /// Removes every index in <paramref name="indices"/> that is a member, by the same
        /// swap-and-pop, in the same order, as a run of <see cref="Remove"/> calls: the dense
        /// order afterwards is identical. Non-members, negatives and repeats are skipped. The
        /// structural version moves once, only when something was removed. Returns the number removed.
        /// </summary>
        internal int RemoveBatch(int* indices, int count)
        {
            int* sparse = (int*)_sparse.GetUnsafePtr();
            int* dense = (int*)_dense.GetUnsafePtr();
            T* data = (T*)_data.GetUnsafePtr();
            int sparseLength = _sparse.Length;
            int n = _count, removed = 0;
            for (int i = 0; i < count; i++)
            {
                int e = indices[i];
                if ((uint)e >= (uint)sparseLength) continue;
                int d = sparse[e];
                if (d < 0 || d >= n) continue;
                int last = n - 1;
                if (d != last)
                {
                    int lastEntity = dense[last];
                    CheckEntityIndex(lastEntity, sparseLength);
                    dense[d] = lastEntity;
                    data[d] = data[last];
                    sparse[lastEntity] = d;
                }
                sparse[e] = -1;
                n--;
                removed++;
            }
            _count = n;
            if (removed > 0) _structuralVersion++;
            return removed;
        }

        public void Clear()
        {
            if (!_sparse.IsCreated) return;

            // Hoisted pointers: the checked indexers cost more than the store itself.
            int* sparse = (int*)_sparse.GetUnsafePtr();
            int* dense = (int*)_dense.GetUnsafeReadOnlyPtr();
            int sparseLength = _sparse.Length;
            for (int i = 0; i < _count; i++)
            {
                int e = dense[i];
                CheckEntityIndex(e, sparseLength);
                sparse[e] = -1;
            }
            _count = 0;
            _structuralVersion++;
        }

        // The dense entity indices are writable from outside (GetEntitySlice, GetDenseEntityPtr),
        // so one used as a raw offset into the sparse array is checked where the NativeArray
        // indexer it replaces checked it: in builds with collection checks, and only there.
        [System.Diagnostics.Conditional("ENABLE_UNITY_COLLECTIONS_CHECKS")]
        private static void CheckEntityIndex(int entityIndex, int sparseLength)
        {
            if ((uint)entityIndex >= (uint)sparseLength)
                throw new IndexOutOfRangeException($"Index {entityIndex} is out of range of '{sparseLength}' Length.");
        }

        public void Dispose()
        {
            if (_isCreated == 0) return;
            _isCreated = 0;

            if (_sparse.IsCreated) _sparse.Dispose();
            if (_dense.IsCreated) _dense.Dispose();
            if (_data.IsCreated) _data.Dispose();
            _count = 0;
        }

        /// <summary>
        /// Ceiling on the sparse array, and therefore on the entity index space a component
        /// storage can address.
        /// </summary>
        /// <remarks>
        /// Internal rather than private so that entity creation can enforce the same ceiling
        /// up front. Today an entity minted with an index at or above this limit is only
        /// rejected when its first component is added, as a "sparse capacity" error that names
        /// neither the entity nor the real constraint.
        /// </remarks>
        internal const int MaxSparseCapacity = 1_048_576;

        // The dense arrays hold one entry per distinct entity index, so they can never need
        // more room than the sparse array is allowed to have.
        private const int MaxDenseCapacity = MaxSparseCapacity;

        private void EnsureSparseCapacity(int required)
        {
            if (required <= _sparse.Length) return;

            if (required > MaxSparseCapacity)
                throw new InvalidOperationException(
                    $"Entity index requires sparse capacity {required} which exceeds maximum {MaxSparseCapacity}");

            // Use long arithmetic to prevent int overflow when _sparse.Length is large,
            // then clamp to MaxSparseCapacity.
            long grown = (long)_sparse.Length * 3 / 2;
            long target = Math.Max(required, grown);
            int newCapacity = (int)Math.Min(target, MaxSparseCapacity);
            var newSparse = new NativeArray<int>(newCapacity, _allocator);

            NativeArray<int>.Copy(_sparse, newSparse, _sparse.Length);

            int* ptr = (int*)newSparse.GetUnsafePtr();
            UnsafeUtility.MemSet(ptr + _sparse.Length, 0xFF, (newCapacity - _sparse.Length) * sizeof(int));

            _sparse.Dispose();
            _sparse = newSparse;
            _structuralVersion++;
        }

        private void EnsureDenseCapacity(int required)
        {
            if (required <= _dense.Length) return;

            if (required > MaxDenseCapacity)
                throw new InvalidOperationException(
                    $"Dense capacity {required} exceeds maximum {MaxDenseCapacity}");

            // Long arithmetic for the same reason as EnsureSparseCapacity: `_dense.Length * 3`
            // wraps negative once the array passes ~715M entries, Math.Max would then pick
            // `required`, and growth would degenerate from 1.5x-amortised to one reallocation
            // and full copy of both arrays per Add.
            long grown = (long)_dense.Length * 3 / 2;
            long target = Math.Max(required, grown);
            int newCapacity = (int)Math.Min(target, MaxDenseCapacity);

            // Both arrays are allocated before either field is replaced. _dense.Length is the
            // capacity check for both, so committing _dense first and then failing to
            // allocate _data would permanently leave the set believing it has room in an
            // array that never grew.
            var newDense = new NativeArray<int>(newCapacity, _allocator);
            NativeArray<T> newData;
            try
            {
                newData = new NativeArray<T>(newCapacity, _allocator);
            }
            catch
            {
                newDense.Dispose();
                throw;
            }

            NativeArray<int>.Copy(_dense, newDense, _count);
            NativeArray<T>.Copy(_data, newData, _count);

            _dense.Dispose();
            _dense = newDense;
            _data.Dispose();
            _data = newData;
            _structuralVersion++;
        }

        public Enumerator GetEnumerator() => new Enumerator(this);

        public struct Enumerator
        {
            private readonly SparseSet<T> _set;
            private int _index;

            internal Enumerator(SparseSet<T> set)
            {
                _set = set;
                _index = -1;
            }

            public bool MoveNext()
            {
                _index++;
                return _index < _set._count;
            }

            public (int entityIndex, T component) Current => (_set._dense[_index], _set._data[_index]);

            public void Reset() => _index = -1;
        }
    }
}
