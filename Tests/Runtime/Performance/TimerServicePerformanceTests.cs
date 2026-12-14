using NUnit.Framework;
using Strada.Core.Services;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    [TestFixture]
    [Category("Performance")]
    public sealed class TimerServicePerformanceTests
    {
        [Test]
        public void Benchmark_1k_ActiveTimers_Update()
        {
            var timerService = new TimerService();

            for (var i = 0; i < 1000; i++)
            {
                timerService.After(100f + i * 0.1f, () => { });
            }

            Bench.Measure("TimerServicePerformanceTests.Benchmark_1k_ActiveTimers_Update", () =>
            {
                timerService.Update(0.016f);
            }, warmup: 10, samples: 50);

            timerService.Dispose();
        }

        [Test]
        public void Benchmark_TimerCreation_10k()
        {
            var timerService = new TimerService();

            Bench.Measure("TimerServicePerformanceTests.Benchmark_TimerCreation_10k", () =>
            {
                for (var i = 0; i < 10000; i++)
                {
                    timerService.After(100f, () => { });
                }
            }, warmup: 3, samples: 10);

            timerService.Dispose();
        }

        [Test]
        public void Benchmark_TimerExpiration_1k()
        {
            var timerService = new TimerService();
            var count = 0;

            for (var i = 0; i < 1000; i++)
            {
                timerService.After(0.001f * i, () => count++);
            }

            Bench.Measure("TimerServicePerformanceTests.Benchmark_TimerExpiration_1k", () =>
            {
                timerService.Update(2f);
            }, warmup: 1, samples: 5, reset: () =>
            {
                timerService.Dispose();
                timerService = new TimerService();
                count = 0;
                for (var i = 0; i < 1000; i++)
                {
                    timerService.After(0.001f * i, () => count++);
                }
            });

            timerService.Dispose();
        }
    }
}
