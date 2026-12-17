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

        [Test]
        public void SchedulingDoesNotWaitForThePendingJob()
        {
            // The scheduler takes the pending handle as a dependency; it must not Complete it.
            // The first job is sized to run for well over a second (4096 entities x 2M rounds),
            // so a scheduler that waited synchronously would leave it completed here.
            var first = EntityJobs.Schedule(new SlowIncrementJob { Rounds = 2000000 }, _storage);
            var second = EntityJobs.Schedule(new DoubleJob(), _storage);

            Assert.That(first.IsCompleted, Is.False,
                "scheduling the second job must not have synchronously completed the first");
            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(first, second), Is.True);
            second.Complete();
            _storage.CompletePendingJobs();
            AssertAll(4);
        }

        public struct Tag : IComponent { public int Value; }

        [BurstCompile]
        public struct TwoStorageJob : IJobComponent<Counter, Tag>
        {
            [BurstCompile]
            public void Execute(int entity, ref Counter c, ref Tag t) { c.Value += 1; t.Value += 1; }
        }

        [Test]
        public void JobOverTwoStorages_DependsOnJobsPendingOnEitherStorage()
        {
            var tags = _manager.Store.GetOrCreateStorage<Tag>();
            for (var i = 1; i <= Entities; i++) tags.Add(i, new Tag());
            var onCounter = EntityJobs.Schedule(new SlowIncrementJob { Rounds = 20000 }, _storage);

            var both = EntityJobs.Schedule(new TwoStorageJob(), _storage, tags);
            var later = EntityJobs.Schedule(new DoubleJob(), _storage);

            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(onCounter, both), Is.True, "the two-storage job waits for the counter job");
            Assert.That(JobHandle.CheckFenceIsDependencyOrDidSyncFence(both, later), Is.True, "and a later counter job waits for the two-storage job");
            later.Complete();
            _storage.CompletePendingJobs();
            tags.CompletePendingJobs();
            AssertAll((1 + 1 + 1) * 2);
            Assert.That(tags.Get(1).Value, Is.EqualTo(1));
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
