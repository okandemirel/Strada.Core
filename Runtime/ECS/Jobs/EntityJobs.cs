using System.Runtime.CompilerServices;
using Strada.Core.ECS.Storage;
using Unity.Jobs;

namespace Strada.Core.ECS.Jobs
{
    /// <summary>
    /// Schedules <see cref="ComponentJobParallel{TJob, T1}"/> and its higher-arity siblings over
    /// component storages.
    /// </summary>
    /// <remarks>
    /// <para><b>AOT / IL2CPP: every concrete job must be registered.</b> The jobs scheduled here
    /// are generic, and their only construction site is inside these generic methods, which are in
    /// turn reached only through further generic methods
    /// (<c>EntityManagerJobExtensions.ScheduleParallel</c>, <c>JobSystemBase.ScheduleParallel</c>,
    /// <c>BurstSystem.OnSchedule</c>). Burst's AOT compiler discovers generic job instantiations by
    /// static analysis of concrete <c>new Job&lt;A, B&gt;()</c> expressions; an instantiation that
    /// exists only through a generic method's type parameters is invisible to it and is silently
    /// left uncompiled — the job still runs on a player build, just as managed IL2CPP code at a
    /// fraction of the speed the Editor measurement suggests.</para>
    /// <para>Strada's source generator emits these registrations for every non-generic
    /// <c>IJobComponent</c> struct that carries its own <c>[BurstCompile]</c> and that
    /// assembly-level code can name (M02-07), in any assembly
    /// that references Unity.Jobs and Strada.Core, skipping a wrapper already registered by hand.
    /// A job it cannot name (a <c>private</c> nested struct, a job in a generic type) still needs
    /// the attributes written out. By hand, declare each concrete combination once, anywhere in
    /// the assembly that defines the job:
    /// <code>
    /// [assembly: Unity.Jobs.RegisterGenericJobType(
    ///     typeof(Strada.Core.ECS.Jobs.ComponentJobParallel&lt;MoveJob, Position, Velocity&gt;))]
    /// [assembly: Unity.Jobs.RegisterGenericJobType(
    ///     typeof(Strada.Core.ECS.Jobs.ComponentJobParallelAligned&lt;MoveJob, Position, Velocity&gt;))]
    /// </code>
    /// <para>Two-component jobs have two shapes: the aligned one runs when both storages hold the
    /// same entities in the same order (see <see cref="ComponentJobParallelAligned{TJob, T1, T2}"/>);
    /// register both.</para>
    /// </para>
    /// </remarks>
    public static class EntityJobs
    {
        /// <summary>
        /// 64 entities per batch. Measured, not guessed: batches sized from the worker count
        /// (a few thousand entities each) made the 100k parallel move job 3x SLOWER in the
        /// editor — the scheduler spreads small batches across workers far better than it
        /// spreads a handful of large ones. Zero or a negative request means this default.
        /// </summary>
        public const int DefaultBatchSize = 64;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static int ResolveBatchSize(int requested, int count) => requested > 0 ? requested : DefaultBatchSize;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static JobHandle Schedule<TJob, T1>(
            TJob job,
            ComponentStorage<T1> storage,
            int batchSize = DefaultBatchSize,
            JobHandle dependency = default)
            where TJob : struct, IJobComponent<T1>
            where T1 : unmanaged, IComponent
        {
            // The storage's own pending jobs join the dependency: a job over a storage waits
            // for every job already scheduled over it, so two systems that touch the same
            // component chain instead of racing on the same memory (ECS-01). The raw accessor
            // is used because scheduling must not itself wait for those jobs.
            if (storage.HasPendingJobs) dependency = JobHandle.CombineDependencies(dependency, storage.PendingJobs);
            ref var set = ref storage.GetSparseSetForSchedule();
            if (set.Count == 0) return dependency;

            unsafe
            {
                var handle = new ComponentJobParallel<TJob, T1>
                {
                    UserJob = job,
                    EntityIds = set.GetDenseEntityReadOnlyPtr(),
                    Components1 = set.GetDataPtr(),
                    SparseIndex1 = set.GetSparseReadOnlyPtr(),
                    MaxSparse1 = set.SparseCapacity
                }.Schedule(set.Count, ResolveBatchSize(batchSize, set.Count), dependency);
                // Structural changes to these storages must now wait for this job.
                storage.AddDependency(handle);
                return handle;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static JobHandle Schedule<TJob, T1, T2>(
            TJob job,
            ComponentStorage<T1> storage1,
            ComponentStorage<T2> storage2,
            int batchSize = DefaultBatchSize,
            JobHandle dependency = default)
            where TJob : struct, IJobComponent<T1, T2>
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
        {
            // Combining handles is a native call; skip it when nothing is pending (the
            // common case for a job scheduled and completed every frame).
            if (storage1.HasPendingJobs || storage2.HasPendingJobs)
                dependency = JobHandle.CombineDependencies(dependency, storage1.PendingJobs, storage2.PendingJobs);
            ref var set1 = ref storage1.GetSparseSetForSchedule();
            ref var set2 = ref storage2.GetSparseSetForSchedule();
            if (set1.Count == 0 || set2.Count == 0) return dependency;

            bool iterateFirst = set1.Count <= set2.Count;

            unsafe
            {
                if (storage1.IsAlignedWith(storage2))
                {
                    var aligned = new ComponentJobParallelAligned<TJob, T1, T2>
                    {
                        UserJob = job,
                        EntityIds = set1.GetDenseEntityReadOnlyPtr(),
                        Components1 = set1.GetDataPtr(),
                        Components2 = set2.GetDataPtr(),
                    }.Schedule(set1.Count, ResolveBatchSize(batchSize, set1.Count), dependency);
                    storage1.AddDependency(aligned);
                    storage2.AddDependency(aligned);
                    return aligned;
                }

                var handle = new ComponentJobParallel<TJob, T1, T2>
                {
                    UserJob = job,
                    EntityIds = iterateFirst ? set1.GetDenseEntityReadOnlyPtr() : set2.GetDenseEntityReadOnlyPtr(),
                    Components1 = set1.GetDataPtr(),
                    Components2 = set2.GetDataPtr(),
                    SparseIndex1 = set1.GetSparseReadOnlyPtr(),
                    SparseIndex2 = set2.GetSparseReadOnlyPtr(),
                    MaxSparse1 = set1.SparseCapacity,
                    MaxSparse2 = set2.SparseCapacity,
                    Primary = iterateFirst ? 1 : 2
                }.Schedule(iterateFirst ? set1.Count : set2.Count, ResolveBatchSize(batchSize, iterateFirst ? set1.Count : set2.Count), dependency);
                // Structural changes to these storages must now wait for this job.
                storage1.AddDependency(handle);
                storage2.AddDependency(handle);
                return handle;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static JobHandle Schedule<TJob, T1, T2, T3>(
            TJob job,
            ComponentStorage<T1> storage1,
            ComponentStorage<T2> storage2,
            ComponentStorage<T3> storage3,
            int batchSize = DefaultBatchSize,
            JobHandle dependency = default)
            where TJob : struct, IJobComponent<T1, T2, T3>
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
            where T3 : unmanaged, IComponent
        {
            dependency = JobHandle.CombineDependencies(dependency,
                JobHandle.CombineDependencies(storage1.PendingJobs, storage2.PendingJobs, storage3.PendingJobs));
            ref var set1 = ref storage1.GetSparseSetForSchedule();
            ref var set2 = ref storage2.GetSparseSetForSchedule();
            ref var set3 = ref storage3.GetSparseSetForSchedule();
            if (set1.Count == 0 || set2.Count == 0 || set3.Count == 0) return dependency;

            int minCount = set1.Count;
            unsafe
            {
                int* entityIds = set1.GetDenseEntityReadOnlyPtr();
                if (set2.Count < minCount) { minCount = set2.Count; entityIds = set2.GetDenseEntityReadOnlyPtr(); }
                if (set3.Count < minCount) { minCount = set3.Count; entityIds = set3.GetDenseEntityReadOnlyPtr(); }

                var handle = new ComponentJobParallel<TJob, T1, T2, T3>
                {
                    UserJob = job,
                    EntityIds = entityIds,
                    Components1 = set1.GetDataPtr(),
                    Components2 = set2.GetDataPtr(),
                    Components3 = set3.GetDataPtr(),
                    SparseIndex1 = set1.GetSparseReadOnlyPtr(),
                    SparseIndex2 = set2.GetSparseReadOnlyPtr(),
                    SparseIndex3 = set3.GetSparseReadOnlyPtr(),
                    MaxSparse1 = set1.SparseCapacity,
                    MaxSparse2 = set2.SparseCapacity,
                    MaxSparse3 = set3.SparseCapacity
                }.Schedule(minCount, ResolveBatchSize(batchSize, minCount), dependency);
                // Structural changes to these storages must now wait for this job.
                storage1.AddDependency(handle);
                storage2.AddDependency(handle);
                storage3.AddDependency(handle);
                return handle;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static JobHandle Schedule<TJob, T1, T2, T3, T4>(
            TJob job,
            ComponentStorage<T1> storage1,
            ComponentStorage<T2> storage2,
            ComponentStorage<T3> storage3,
            ComponentStorage<T4> storage4,
            int batchSize = DefaultBatchSize,
            JobHandle dependency = default)
            where TJob : struct, IJobComponent<T1, T2, T3, T4>
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
            where T3 : unmanaged, IComponent
            where T4 : unmanaged, IComponent
        {
            dependency = JobHandle.CombineDependencies(
                JobHandle.CombineDependencies(dependency, storage1.PendingJobs, storage2.PendingJobs),
                JobHandle.CombineDependencies(storage3.PendingJobs, storage4.PendingJobs));
            ref var set1 = ref storage1.GetSparseSetForSchedule();
            ref var set2 = ref storage2.GetSparseSetForSchedule();
            ref var set3 = ref storage3.GetSparseSetForSchedule();
            ref var set4 = ref storage4.GetSparseSetForSchedule();
            if (set1.Count == 0 || set2.Count == 0 || set3.Count == 0 || set4.Count == 0) return dependency;

            int minCount = set1.Count;
            unsafe
            {
                int* entityIds = set1.GetDenseEntityReadOnlyPtr();
                if (set2.Count < minCount) { minCount = set2.Count; entityIds = set2.GetDenseEntityReadOnlyPtr(); }
                if (set3.Count < minCount) { minCount = set3.Count; entityIds = set3.GetDenseEntityReadOnlyPtr(); }
                if (set4.Count < minCount) { minCount = set4.Count; entityIds = set4.GetDenseEntityReadOnlyPtr(); }

                var handle = new ComponentJobParallel<TJob, T1, T2, T3, T4>
                {
                    UserJob = job,
                    EntityIds = entityIds,
                    Components1 = set1.GetDataPtr(),
                    Components2 = set2.GetDataPtr(),
                    Components3 = set3.GetDataPtr(),
                    Components4 = set4.GetDataPtr(),
                    SparseIndex1 = set1.GetSparseReadOnlyPtr(),
                    SparseIndex2 = set2.GetSparseReadOnlyPtr(),
                    SparseIndex3 = set3.GetSparseReadOnlyPtr(),
                    SparseIndex4 = set4.GetSparseReadOnlyPtr(),
                    MaxSparse1 = set1.SparseCapacity,
                    MaxSparse2 = set2.SparseCapacity,
                    MaxSparse3 = set3.SparseCapacity,
                    MaxSparse4 = set4.SparseCapacity
                }.Schedule(minCount, ResolveBatchSize(batchSize, minCount), dependency);
                // Structural changes to these storages must now wait for this job.
                storage1.AddDependency(handle);
                storage2.AddDependency(handle);
                storage3.AddDependency(handle);
                storage4.AddDependency(handle);
                return handle;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Run<TJob, T1>(TJob job, ComponentStorage<T1> storage)
            where TJob : struct, IJobComponent<T1>
            where T1 : unmanaged, IComponent
            => Schedule(job, storage).Complete();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Run<TJob, T1, T2>(TJob job, ComponentStorage<T1> s1, ComponentStorage<T2> s2)
            where TJob : struct, IJobComponent<T1, T2>
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
            => Schedule(job, s1, s2).Complete();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Run<TJob, T1, T2, T3>(TJob job, ComponentStorage<T1> s1, ComponentStorage<T2> s2, ComponentStorage<T3> s3)
            where TJob : struct, IJobComponent<T1, T2, T3>
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
            where T3 : unmanaged, IComponent
            => Schedule(job, s1, s2, s3).Complete();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static void Run<TJob, T1, T2, T3, T4>(TJob job, ComponentStorage<T1> s1, ComponentStorage<T2> s2, ComponentStorage<T3> s3, ComponentStorage<T4> s4)
            where TJob : struct, IJobComponent<T1, T2, T3, T4>
            where T1 : unmanaged, IComponent
            where T2 : unmanaged, IComponent
            where T3 : unmanaged, IComponent
            where T4 : unmanaged, IComponent
            => Schedule(job, s1, s2, s3, s4).Complete();
    }
}
