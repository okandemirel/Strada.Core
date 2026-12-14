using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Storage
{
    /// <summary>
    /// M02-05: DestroyEntity used to complete the pending jobs of EVERY storage, because each
    /// storage's Remove waited for its jobs before finding out the entity was not in it. A
    /// running job over components the entity does not have must keep running.
    /// </summary>
    [TestFixture]
    public class DestroyEntityJobSyncTests
    {
        private struct Moving : IComponent { public float X; }
        private struct Tag : IComponent { public int V; }

        private struct NoopJob : IJob { public void Execute() { } }

        /// <summary>
        /// Busy for a while, then writes <see cref="Value"/> into one dense slot through a raw
        /// pointer, as the ECS jobs do. The delay makes "removal ran before the job finished"
        /// deterministic: the write lands after any premature swap-remove.
        /// </summary>
        private unsafe struct LateWriterJob : IJob
        {
            [NativeDisableUnsafePtrRestriction] public Moving* Data;
            public int Slot;
            public float Value;
            public NativeArray<float> Spin;
            public void Execute()
            {
                for (int r = 0; r < 200; r++)
                    for (int i = 0; i < Spin.Length; i++) Spin[i] = Spin[i] * 0.999f + 1f;
                Data[Slot].X = Value;
            }
        }

        private EntityManager _em;

        [SetUp]
        public void SetUp() => _em = new EntityManager();

        [TearDown]
        public void TearDown() => _em?.Dispose();

        [Test]
        public void DestroyEntity_WithoutTheComponent_LeavesThatStoragesJobsPending()
        {
            var mover = _em.CreateEntity();
            _em.AddComponent(mover, new Moving { X = 1 });
            var unrelated = _em.CreateEntity();
            _em.AddComponent(unrelated, new Tag { V = 1 });

            var moving = _em.Store.GetOrCreateStorage<Moving>();
            var handle = new NoopJob().Schedule();
            moving.AddDependency(handle);

            _em.DestroyEntity(unrelated);

            Assert.IsTrue(moving.HasPendingJobs, "destroying an entity without Moving must not wait for Moving's jobs");
            Assert.IsFalse(_em.Exists(unrelated));
            moving.CompletePendingJobs();
        }

        [Test]
        public unsafe void DestroyEntity_WithTheComponent_CompletesThatStoragesJobsBeforeCompacting()
        {
            // The destroyed entity is dense slot 0, the survivor slot 1. A job is still writing
            // the survivor's slot. The removal must wait for it before the swap-remove moves the
            // survivor down into slot 0; otherwise the job's write lands in the dead tail and the
            // survivor keeps its stale value.
            var mover = _em.CreateEntity();
            _em.AddComponent(mover, new Moving { X = 1 });
            var survivor = _em.CreateEntity();
            _em.AddComponent(survivor, new Moving { X = 2 });

            var moving = _em.Store.GetOrCreateStorage<Moving>();
            ref var set = ref moving.GetSparseSet();
            Assert.AreEqual(1, set.GetDenseIndex(survivor.Index), "test layout: survivor in slot 1");
            var spin = new NativeArray<float>(100_000, Allocator.TempJob);
            try
            {
                var handle = new LateWriterJob { Data = set.GetDataPtr(), Slot = 1, Value = 42f, Spin = spin }.Schedule();
                moving.AddDependency(handle);

                _em.DestroyEntity(mover);

                Assert.IsFalse(moving.HasPendingJobs, "a structural change to a storage waits for its jobs");
                Assert.AreEqual(1, moving.Count);
                Assert.IsFalse(moving.Contains(mover.Index));
                Assert.AreEqual(42f, _em.GetComponent<Moving>(survivor).X, "the job's write to the survivor was lost to compaction");
            }
            finally
            {
                moving.CompletePendingJobs();
                spin.Dispose();
            }
        }

        [Test]
        public void RemoveComponent_NotPresent_ReturnsFalse_WithoutCompletingJobs()
        {
            var e = _em.CreateEntity();
            var moving = _em.Store.GetOrCreateStorage<Moving>();
            moving.AddDependency(new NoopJob().Schedule());

            Assert.IsFalse(moving.Remove(e.Index));
            Assert.IsTrue(moving.HasPendingJobs);
            moving.CompletePendingJobs();
        }
    }
}
