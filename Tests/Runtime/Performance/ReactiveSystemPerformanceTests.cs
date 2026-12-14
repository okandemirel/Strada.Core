using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Reactive;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    [TestFixture]
    [Category("Performance")]
    public sealed class ReactiveSystemPerformanceTests
    {
        private struct TestComponent : IComponent
        {
            public int Value;
        }

        [Test]
        public void Benchmark_ReactiveAdd_10k()
        {
            var storage = new ReactiveComponentStorage<TestComponent>(16384, 16384);
            var addCount = 0;

            storage.SubscribeOnAdd((entity, component) => addCount++);

            Bench.Measure("ReactiveSystemPerformanceTests.Benchmark_ReactiveAdd_10k", () =>
            {
                for (var i = 0; i < 10000; i++)
                {
                    storage.Add(i, new TestComponent { Value = i });
                }
            }, warmup: 1, samples: 5, reset: () =>
            {
                storage.Clear();
                addCount = 0;
            });

            // The harness owns how many warmup and measurement passes ran, so assert on a pass
            // this test controls. Previously nothing here could fail: a storage that dropped
            // every OnAdd notification would still report a green benchmark.
            storage.Clear();
            addCount = 0;
            for (var i = 0; i < 10000; i++)
                storage.Add(i, new TestComponent { Value = i });

            Assert.AreEqual(10000, addCount, "Every Add should raise exactly one OnAdd");
            Assert.AreEqual(10000, storage.Count);

            storage.Dispose();
        }

        [Test]
        public void Benchmark_ReactiveChange_10k()
        {
            var storage = new ReactiveComponentStorage<TestComponent>(16384, 16384);
            var changeCount = 0;

            for (var i = 0; i < 10000; i++)
            {
                storage.Add(i, new TestComponent { Value = i });
            }

            storage.SubscribeOnChange((entity, old, newVal) => changeCount++);

            Bench.Measure("ReactiveSystemPerformanceTests.Benchmark_ReactiveChange_10k", () =>
            {
                for (var i = 0; i < 10000; i++)
                {
                    storage.Set(i, new TestComponent { Value = i + 1 });
                }
            }, warmup: 3, samples: 10);

            changeCount = 0;
            for (var i = 0; i < 10000; i++)
                storage.Set(i, new TestComponent { Value = i + 2 });

            Assert.AreEqual(10000, changeCount, "Every Set on an existing entity should raise exactly one OnChange");

            storage.Dispose();
        }

        [Test]
        public void Benchmark_MultipleSubscribers_10k()
        {
            var storage = new ReactiveComponentStorage<TestComponent>(16384, 16384);
            var counts = new int[5];

            storage.SubscribeOnAdd((e, c) => counts[0]++);
            storage.SubscribeOnAdd((e, c) => counts[1]++);
            storage.SubscribeOnAdd((e, c) => counts[2]++);
            storage.SubscribeOnAdd((e, c) => counts[3]++);
            storage.SubscribeOnAdd((e, c) => counts[4]++);

            Bench.Measure("ReactiveSystemPerformanceTests.Benchmark_MultipleSubscribers_10k", () =>
            {
                for (var i = 0; i < 10000; i++)
                {
                    storage.Add(i, new TestComponent { Value = i });
                }
            }, warmup: 1, samples: 5, reset: () =>
            {
                storage.Clear();
                for (var i = 0; i < 5; i++) counts[i] = 0;
            });

            storage.Clear();
            for (var i = 0; i < 5; i++) counts[i] = 0;
            for (var i = 0; i < 10000; i++)
                storage.Add(i, new TestComponent { Value = i });

            for (var s = 0; s < 5; s++)
                Assert.AreEqual(10000, counts[s], $"Subscriber {s} should have been notified for every Add");

            storage.Dispose();
        }

        [Test]
        public void Benchmark_NonReactive_Baseline_10k()
        {
            var storage = new Strada.Core.ECS.Storage.ComponentStorage<TestComponent>(16384, 16384);

            // This is the baseline the three reactive benchmarks above are meant to be read
            // against, so it runs with the same warm-up, sample count and reset as they do.
            Bench.Measure("ReactiveSystemPerformanceTests.Benchmark_NonReactive_Baseline_10k", () =>
            {
                for (var i = 0; i < 10000; i++)
                {
                    storage.Add(i, new TestComponent { Value = i });
                }
            }, warmup: 1, samples: 5, reset: () => storage.Clear());

            storage.Clear();
            for (var i = 0; i < 10000; i++)
                storage.Add(i, new TestComponent { Value = i });

            Assert.AreEqual(10000, storage.Count);

            storage.Dispose();
        }
    }
}
