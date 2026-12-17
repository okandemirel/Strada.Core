using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Strada.Core.ECS.Query;
using Strada.Core.ECS.Storage;
using Unity.Burst;
using Unity.Jobs;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Jobs
{
    /// <summary>
    /// ECS-01: two jobs scheduled over the same component storage without an explicit
    /// dependency ran concurrently on the same memory, and a synchronous Get/Set or query
    /// on the main thread did not wait for a job still writing. The storage's pending
    /// handle is now part of every schedule's dependency and every synchronous access.
    /// </summary>
    [TestFixture]
    public class JobDependencyHandoverTests
    {
        public struct Counter : IComponent
        {
            public int Value;
        }

        // Slow on purpose: enough work per entity that a second job scheduled a moment
        // later would overlap it if nothing chained them.
        [BurstCompile]
        public struct SlowIncrementJob : IJobComponent<Counter>
        {
            public int Rounds;

            [BurstCompile]
            public void Execute(int entity, ref Counter c)
            {
                var acc = 0;
                for (var i = 0; i < Rounds; i++) acc += (i * 31) ^ entity;
                // The sum feeds the result through a branch the compiler cannot fold away, and
                // it is never taken (acc is a plain int, never int.MinValue - entity), so the
                // observable increment stays exactly +1.
                c.Value += acc == int.MinValue - entity ? 2 : 1;
            }
        }

        [BurstCompile]
        public struct DoubleJob : IJobComponent<Counter>
        {
            [BurstCompile]
            public void Execute(int entity, ref Counter c) => c.Value *= 2;
        }

        private EntityManager _manager;
        private ComponentStorage<Counter> _storage;
        private const int Entities = 4096;

        [SetUp]
        public void SetUp()
        {
            _manager = new EntityManager(Entities + 16);
            for (var i = 0; i < Entities; i++)
            {
                var e = _manager.CreateEntity();
                _manager.AddComponent(e, new Counter { Value = 1 });
            }
            _storage = _manager.Store.GetOrCreateStorage<Counter>();
        }

        [TearDown]
        public void TearDown() => _manager.Dispose();

        [Test]
        public void SecondJobOnTheSameStorage_DependsOnTheFirst()
        {
            var first = EntityJobs.Schedule(new SlowIncrementJob { Rounds = 20000 }, _storage);
            var second = EntityJobs.Schedule(new DoubleJob(), _storage);

            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(first, second), Is.True,
                "a job over a storage must wait for the jobs already scheduled over it");

            second.Complete();
            _manager.Store.GetOrCreateStorage<Counter>().CompletePendingJobs();
            AssertAll((1 + 1) * 2);
        }

        [Test]
        public void SecondJobOnTheSameStorage_SeesTheFirstJobsResult_EveryTime()
        {
            for (var round = 0; round < 20; round++)
            {
                EntityJobs.Schedule(new SlowIncrementJob { Rounds = 5000 }, _storage);
                var handle = EntityJobs.Schedule(new DoubleJob(), _storage);
                handle.Complete();
                _storage.CompletePendingJobs();
            }
            // Each round: v = (v + 1) * 2, starting from 1.
            var value = 1;
            for (var round = 0; round < 20; round++) value = (value + 1) * 2;
            AssertAll(value);
        }

        [Test]
        public void SynchronousGet_WaitsForThePendingJob()
        {
            var e = new Entity(1, 1);
            Assert.That(_manager.Exists(e), Is.True);
            EntityJobs.Schedule(new SlowIncrementJob { Rounds = 50000 }, _storage);

            var value = _manager.GetComponent<Counter>(e).Value;

            Assert.That(value, Is.EqualTo(2), "a main-thread read must not observe the storage mid-job");
        }

        [Test]
        public void SynchronousSet_IsNotOverwrittenByThePendingJob()
        {
            var e = new Entity(1, 1);
            EntityJobs.Schedule(new SlowIncrementJob { Rounds = 50000 }, _storage);

            _manager.SetComponent(e, new Counter { Value = 100 });

            Assert.That(_manager.GetComponent<Counter>(e).Value, Is.EqualTo(100));
        }

        [Test]
        public void Query_WaitsForThePendingJob()
        {
            EntityJobs.Schedule(new SlowIncrementJob { Rounds = 50000 }, _storage);

            var min = int.MaxValue;
            _manager.ForEach<Counter>((int entity, ref Counter c) => { if (c.Value < min) min = c.Value; });

            Assert.That(min, Is.EqualTo(2));
        }

        /// <summary>
        /// Holds every worker that runs it until the main thread opens the gate (or a bound runs
        /// out, so a scheduler that waits for it cannot hang the editor). Not Burst-compiled: it
        /// reads a static field and the clock, which only managed code may.
        /// </summary>
        private struct GateJob : IJob
        {
            public void Execute()
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (System.Threading.Volatile.Read(ref s_gateOpen) == 0)
                {
                    if (clock.ElapsedMilliseconds > GateTimeoutMs)
                    {
                        System.Threading.Volatile.Write(ref s_gateTimedOut, 1);
                        return;
                    }
                    System.Threading.Thread.Yield();
                }
            }
        }

        private const int GateTimeoutMs = 10000;
        private static int s_gateOpen;
        private static int s_gateTimedOut;

        [Test]
        public void SchedulingDoesNotWaitForThePendingJob()
        {
            // The scheduler takes the pending handle as a dependency; it must not Complete it.
            // M09-87: this used to rely on a 2M-round job outlasting the second Schedule call.
            // The first job now cannot finish until the gate opens, which happens only after the
            // second Schedule has returned; a scheduler that waited would sit out the gate's
            // timeout, and the first job would then be complete.
            s_gateOpen = 0;
            s_gateTimedOut = 0;
            var gate = new GateJob().Schedule();
            JobHandle.ScheduleBatchedJobs();
            JobHandle first = default, second = default;
            try
            {
                first = EntityJobs.Schedule(new SlowIncrementJob { Rounds = 10 }, _storage, dependency: gate);
                second = EntityJobs.Schedule(new DoubleJob(), _storage);

                Assert.That(first.IsCompleted, Is.False,
                    "scheduling the second job must not have synchronously completed the first");
                Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(first, second), Is.True);
            }
            finally
            {
                System.Threading.Volatile.Write(ref s_gateOpen, 1);
                gate.Complete();
                second.Complete();
                _storage.CompletePendingJobs();
            }
            Assert.That(s_gateTimedOut, Is.EqualTo(0), "the gate was held open until its timeout");
            AssertAll(4);
        }

        public struct Tag : IComponent { public int Value; }

        [BurstCompile]
        public struct TwoStorageJob : IJobComponent<Counter, Tag>
        {
            [BurstCompile]
            public void Execute(int entity, ref Counter c, ref Tag t) { c.Value += 1; t.Value += 1; }
        }

        [BurstCompile]
        public struct TagIncrementJob : IJobComponent<Tag>
        {
            [BurstCompile]
            public void Execute(int entity, ref Tag t) => t.Value += 1;
        }

        [BurstCompile]
        public struct TagDoubleJob : IJobComponent<Tag>
        {
            [BurstCompile]
            public void Execute(int entity, ref Tag t) => t.Value *= 2;
        }

        [Test]
        public void JobOverTwoStorages_DependsOnJobsPendingOnEitherStorage()
        {
            var tags = _manager.Store.GetOrCreateStorage<Tag>();
            for (var i = 1; i <= Entities; i++) tags.Add(i, new Tag());
            var onCounter = EntityJobs.Schedule(new SlowIncrementJob { Rounds = 20000 }, _storage);
            // M09-81: only the counter storage had a job before and after; the tag storage's
            // handle bookkeeping was never exercised.
            var onTags = EntityJobs.Schedule(new TagIncrementJob(), tags);

            var both = EntityJobs.Schedule(new TwoStorageJob(), _storage, tags);
            var later = EntityJobs.Schedule(new DoubleJob(), _storage);
            var laterOnTags = EntityJobs.Schedule(new TagDoubleJob(), tags);

            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(onCounter, both), Is.True, "the two-storage job waits for the counter job");
            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(onTags, both), Is.True, "and for the tag job");
            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(both, later), Is.True, "a later counter job waits for the two-storage job");
            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(both, laterOnTags), Is.True, "and so does a later tag job");
            later.Complete();
            laterOnTags.Complete();
            _storage.CompletePendingJobs();
            tags.CompletePendingJobs();
            AssertAll((1 + 1 + 1) * 2);
            for (var i = 1; i <= Entities; i++)
            {
                var value = tags.Get(i).Value;
                if (value != (0 + 1 + 1) * 2)
                    Assert.Fail($"tag {i}: expected {(0 + 1 + 1) * 2}, got {value}");
            }
        }

        private void AssertAll(int expected)
        {
            for (var i = 1; i <= Entities; i++)
            {
                var value = _manager.GetComponent<Counter>(new Entity(i, 1)).Value;
                if (value != expected)
                    Assert.Fail($"entity {i}: expected {expected}, got {value}");
            }
        }
    }
}
