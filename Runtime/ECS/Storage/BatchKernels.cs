using Unity.Burst;

namespace Strada.Core.ECS.Storage
{
    /// <summary>
    /// The per-entity inner loops of the batch structural changes, Burst-compiled and called
    /// directly from the main thread (no job, nothing scheduled).
    /// </summary>
    /// <remarks>
    /// <para>These loops are pure index bookkeeping, so they are written once over <c>int*</c>
    /// and shared by every component type; component values are copied by the generic caller
    /// in bulk, as contiguous runs. Each kernel does only the common case and stops at the first
    /// item that needs anything else (a dead handle where values are positional, an entity that
    /// already holds the component, an index past the sparse array, a full dense array). The
    /// caller handles that item exactly as the per-entity method would, then calls the kernel
    /// again from the next item, so the result is the per-entity loop's result in every case.</para>
    /// <para>Every pointer read or write is bounds-checked against the length passed with it, in
    /// every build; a kernel never throws (Burst-compiled code cannot raise a managed exception
    /// with a useful message), it stops and reports the position, and the caller decides.
    /// Without Burst (disabled in the Editor, or outside Unity) the same methods run as managed
    /// code with the same result.</para>
    /// <para>CompileSynchronously: the Editor otherwise runs the managed version until a
    /// background compile finishes, so the first batches of a session would take the slow path.</para>
    /// </remarks>
    [BurstCompile]
    internal static unsafe class BatchKernels
    {
        /// <summary>
        /// Appends handles from <paramref name="start"/> while the next one is live, fits the
        /// sparse array, does not hold the component yet and the dense array has room. A dead
        /// handle is skipped when <paramref name="skipDead"/> is 1 and stops the run otherwise
        /// (values are positional, and the caller copies them as one contiguous run).
        /// </summary>
        /// <param name="handles">Entity handles as (index, version) pairs.</param>
        /// <param name="count">In: the dense count. Out: the count after the run.</param>
        /// <returns>The position the run stopped at; <paramref name="end"/> when it reached the end.</returns>
        [BurstCompile(CompileSynchronously = true)]
        internal static int AppendHandles(int* handles, int start, int end, int* versions, byte* active, int entityLength,
            int* dense, int* sparse, int sparseLength, int* count, int capacity, int skipDead)
        {
            int c = *count;
            int i = start;
            for (; i < end; i++)
            {
                int index = handles[2 * i];
                if (index <= 0 || index >= entityLength || active[index] != 1 || versions[index] != handles[2 * i + 1])
                {
                    if (skipDead != 0) continue;
                    break;
                }
                if (index >= sparseLength || sparse[index] >= 0 || c >= capacity) break;
                dense[c] = index;
                sparse[index] = c;
                c++;
            }
            *count = c;
            return i;
        }

        /// <summary>
        /// <see cref="AppendHandles"/> for handles the caller has just created, so known live: no
        /// version or active check. A repeat (or an index the set somehow holds already) still
        /// stops the run, so the caller overwrites it as <c>Add</c> would.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int AppendCreated(int* handles, int start, int end,
            int* dense, int* sparse, int sparseLength, int* count, int capacity)
        {
            int c = *count;
            int i = start;
            for (; i < end; i++)
            {
                int index = handles[2 * i];
                if ((uint)index >= (uint)sparseLength || sparse[index] >= 0 || c >= capacity) break;
                dense[c] = index;
                sparse[index] = c;
                c++;
            }
            *count = c;
            return i;
        }

        /// <summary>
        /// <see cref="AppendHandles"/> for bare entity indices (another storage's members): a
        /// member whose entity is not live is skipped, as the per-entity loop over live
        /// entities would skip it.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int AppendMembers(int* members, int start, int end, byte* active, int entityLength,
            int* dense, int* sparse, int sparseLength, int* count, int capacity)
        {
            int c = *count;
            int i = start;
            for (; i < end; i++)
            {
                int index = members[i];
                if (index <= 0 || index >= entityLength || active[index] != 1) continue;
                if (index >= sparseLength || sparse[index] >= 0 || c >= capacity) break;
                dense[c] = index;
                sparse[index] = c;
                c++;
            }
            *count = c;
            return i;
        }

        /// <summary>
        /// Clears the sparse entry of every member when every member's entity is live: the
        /// whole-storage removal. Stops at the first member that is not live (or whose index the
        /// sparse array cannot hold), puts back the entries it already cleared, and returns its
        /// position; returns <paramref name="count"/> when it cleared them all.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int ClearLiveMembers(int* dense, int count, byte* active, int entityLength, int* sparse, int sparseLength)
        {
            for (int i = 0; i < count; i++)
            {
                int index = dense[i];
                if (index <= 0 || index >= entityLength || active[index] != 1 || index >= sparseLength)
                {
                    // Undo: the dense array is untouched, so it still says where each one was.
                    for (int j = 0; j < i; j++) sparse[dense[j]] = j;
                    return i;
                }
                sparse[index] = -1;
            }
            return count;
        }

        /// <summary>
        /// Issues <paramref name="count"/> entities into <paramref name="handles"/>, as as many
        /// CreateEntity calls would: indices are popped from the end of the free list first, then
        /// taken fresh from <paramref name="next"/> on; each version is its slot's previous
        /// version plus one. Checks every index first and writes nothing when one is out of
        /// range; returns -1 on success, otherwise the position of the bad index.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int CreateEntities(int* handles, int count, int* freeList, int freeLength,
            int* versions, byte* active, int entityLength, int next)
        {
            int fromFree = count < freeLength ? count : freeLength;
            for (int i = 0; i < fromFree; i++)
            {
                int index = freeList[freeLength - 1 - i];
                if (index <= 0 || index >= entityLength) return i;
            }
            if (next <= 0 || (long)next + (count - fromFree) > entityLength) return fromFree;

            for (int i = 0; i < count; i++)
            {
                int index = i < fromFree ? freeList[freeLength - 1 - i] : next + (i - fromFree);
                int version = versions[index] + 1;
                versions[index] = version;
                active[index] = 1;
                handles[2 * i] = index;
                handles[2 * i + 1] = version;
            }
            return -1;
        }

        /// <summary>
        /// 1 when every one of the <paramref name="count"/> members is a live entity and the
        /// sparse array maps it back to its own dense slot; 0 otherwise. Reads only.
        /// </summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int AllLiveAndMapped(int* dense, int count, byte* active, int entityLength, int* sparse, int sparseLength)
        {
            int bad = 0;
            for (int i = 0; i < count; i++)
            {
                int index = dense[i];
                // Branch-free: an out-of-range index reads slot 0 instead and is counted bad.
                bool inRange = index > 0 && index < entityLength && index < sparseLength;
                int safe = inRange ? index : 0;
                bad |= !inRange || active[safe] != 1 || sparse[safe] != i ? 1 : 0;
            }
            return bad == 0 ? 1 : 0;
        }

        /// <summary>Number of entries of <paramref name="values"/> that are zero or more.</summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int CountNonNegative(int* values, int length)
        {
            int n = 0;
            for (int i = 0; i < length; i++) n += values[i] >= 0 ? 1 : 0;
            return n;
        }

        /// <summary>Sets the sparse entry of each of the <paramref name="count"/> members to -1; an index outside the sparse array is left alone.</summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static void ResetMembers(int* dense, int count, int* sparse, int sparseLength)
        {
            for (int i = 0; i < count; i++)
            {
                int index = dense[i];
                if ((uint)index < (uint)sparseLength) sparse[index] = -1;
            }
        }

        /// <summary>Largest index among positions [start, end) of an index list (stride 1) or a handle list (stride 2); -1 when empty.</summary>
        [BurstCompile(CompileSynchronously = true)]
        internal static int MaxIndex(int* items, int stride, int start, int end)
        {
            int max = -1;
            for (int i = start; i < end; i++)
            {
                int index = items[stride * i];
                if (index > max) max = index;
            }
            return max;
        }
    }
}
