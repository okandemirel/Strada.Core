using System;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.Tests.Tests.Runtime.Performance;

namespace Strada.Core.Tests.Benchmarks
{
    [TestFixture]
    [Category("Benchmark")]
    public class EventBusSubscribeBenchmarks
    {
        private EventBus _bus;

        [SetUp]
        public void SetUp()
        {
            _bus = new EventBus();
        }

        [TearDown]
        public void TearDown()
        {
            _bus?.Dispose();
        }

        [Test]
        public void EventBus_Subscribe_Unsubscribe_Stress()
        {
            const int iterations = 1000;
            Action<TestEvent>[] handlers = new Action<TestEvent>[iterations];
            var tokens = new Strada.Core.SubscriptionToken[iterations];

            for (int i = 0; i < iterations; i++)
            {
                handlers[i] = e => { };
            }

            // Warmup
            for (int i = 0; i < 100; i++)
            {
                tokens[i] = _bus.Subscribe(handlers[i]);
            }
            for (int i = 0; i < 100; i++)
            {
                tokens[i].Dispose();
            }

            // Each sample starts from the state the base measured it in (reset, untimed):
            // subscribe on a new bus that saw only the 100-handler warm-up above, so every sample
            // pays the handler list's growth past 100; unsubscribe on such a bus holding all.
            void FreshBus()
            {
                _bus.Dispose();
                _bus = new EventBus();
                for (int i = 0; i < 100; i++) tokens[i] = _bus.Subscribe(handlers[i]);
                for (int i = 0; i < 100; i++) tokens[i].Dispose();
            }

            // Benchmark subscribe
            var subscribe = Bench.Measure("EventBusSubscribeBenchmarks.EventBus_Subscribe_Unsubscribe_Stress/Subscribe", () =>
            {
                for (int i = 0; i < iterations; i++)
                {
                    tokens[i] = _bus.Subscribe(handlers[i]);
                }
            }, reset: FreshBus);

            // Benchmark unsubscribe
            var unsubscribe = Bench.Measure("EventBusSubscribeBenchmarks.EventBus_Subscribe_Unsubscribe_Stress/Unsubscribe", () =>
            {
                for (int i = iterations - 1; i >= 0; i--)
                {
                    tokens[i].Dispose();
                }
            }, reset: () =>
            {
                FreshBus();
                for (int i = 0; i < iterations; i++) tokens[i] = _bus.Subscribe(handlers[i]);
            });

            double avgSubscribeNs = subscribe.PerOpNs(iterations);
            double avgUnsubscribeNs = unsubscribe.PerOpNs(iterations);

            UnityEngine.Debug.Log($"[EventBus] Subscribe/Unsubscribe Stress ({iterations} handlers):");
            UnityEngine.Debug.Log($"  Subscribe - Total: {subscribe.MedianMs:F3}ms, Avg: {avgSubscribeNs:F0}ns");
            UnityEngine.Debug.Log($"  Unsubscribe - Total: {unsubscribe.MedianMs:F3}ms, Avg: {avgUnsubscribeNs:F0}ns");

            Assert.AreEqual(0, _bus.GetSubscriberCount<TestEvent>());
        }

        [Test]
        public void EventBus_Publish_With_Many_Subscribers()
        {
            const int subscriberCount = 50;
            const int publishIterations = 1000;
            int callCount = 0;

            for (int i = 0; i < subscriberCount; i++)
            {
                _bus.Subscribe<TestEvent>(e => callCount++);
            }

            // Warmup
            for (int i = 0; i < 100; i++)
            {
                _bus.Publish(new TestEvent { Value = i });
            }
            callCount = 0;

            var r = Bench.Measure("EventBusSubscribeBenchmarks.EventBus_Publish_With_Many_Subscribers", () =>
            {
                for (int i = 0; i < publishIterations; i++)
                {
                    _bus.Publish(new TestEvent { Value = i });
                }
            }, reset: () => callCount = 0);

            double avgNs = r.PerOpNs(publishIterations);

            UnityEngine.Debug.Log($"[EventBus] Publish to {subscriberCount} subscribers ({publishIterations} publishes):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgNs:F0}ns per publish");
            UnityEngine.Debug.Log($"  Total handler calls: {callCount}");

            Assert.AreEqual(publishIterations * subscriberCount, callCount);
        }

        private struct TestEvent
        {
            public int Value;
        }
    }
}
