using System;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.Tests.Tests.Runtime.Performance;

namespace Strada.Core.Tests.Benchmarks
{
    // The [Performance] attribute carried this category before the move to Bench.Measure; CI excludes it from the functional run.
    [Category("Performance")]
    public class ContainerBenchmarks
    {
        private Container _container;

        [SetUp]
        public void Setup()
        {
            var builder = new ContainerBuilder();
            builder.Register<TestService>(Lifetime.Transient);
            builder.Register<SingletonService>(Lifetime.Singleton);
            _container = builder.Build() as Container;
        }

        [TearDown]
        public void Teardown()
        {
            _container?.Dispose();
        }

        [Test]
        public void Resolve_Transient_Benchmark()
        {
            Bench.Measure("ContainerBenchmarks.Resolve_Transient_Benchmark", () =>
            {
                for (int i = 0; i < 1000; i++)
                    _container.Resolve<TestService>();
            }, warmup: 10, samples: 100);
        }

        [Test]
        public void Resolve_Singleton_Benchmark()
        {
            _container.Resolve<SingletonService>();

            Bench.Measure("ContainerBenchmarks.Resolve_Singleton_Benchmark", () =>
            {
                for (int i = 0; i < 1000; i++)
                    _container.Resolve<SingletonService>();
            }, warmup: 10, samples: 100);
        }

        private class TestService { }
        private class SingletonService { }
    }
}
