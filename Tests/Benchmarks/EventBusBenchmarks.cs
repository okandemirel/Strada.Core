using System;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.Tests.Tests.Runtime.Performance;

namespace Strada.Core.Tests.Benchmarks
{
    // The [Performance] attribute carried this category before the move to Bench.Measure; CI excludes it from the functional run.
    [Category("Performance")]
    public class EventBusBenchmarks
    {
        private EventBus _bus;

        [SetUp]
        public void Setup()
        {
            _bus = new EventBus();
        }

        [TearDown]
        public void Teardown()
        {
            _bus?.Dispose();
        }

        [Test]
        public void Publish_Benchmark()
        {
            _bus.Subscribe<TestEvent>(e => { });

            Bench.Measure("EventBusBenchmarks.Publish_Benchmark", () =>
            {
                for (int i = 0; i < 1000; i++)
                    _bus.Publish(new TestEvent { Value = 1 });
            }, warmup: 10, samples: 100);
        }

        [Test]
        public void Publish_NoSubscribers_Benchmark()
        {
            Bench.Measure("EventBusBenchmarks.Publish_NoSubscribers_Benchmark", () =>
            {
                for (int i = 0; i < 1000; i++)
                    _bus.Publish(new TestEvent { Value = 1 });
            }, warmup: 10, samples: 100);
        }

        private struct TestEvent
        {
            public int Value;
        }
    }
}
