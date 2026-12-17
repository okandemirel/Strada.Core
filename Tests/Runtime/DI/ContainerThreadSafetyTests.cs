using System.Threading;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.DI
{
    [TestFixture]
    [Category("ThreadSafety")]
    public class ContainerThreadSafetyTests
    {
        [Test]
        public void Resolve_Singleton_ConcurrentAccess_ReturnsSameInstance()
        {
            var builder = new ContainerBuilder();
            builder.Register<ITestService, TestService>(Lifetime.Singleton);
            using var container = builder.Build();

            const int threadCount = 4;
            const int iterationsPerThread = 25;
            var instances = new ITestService[threadCount * iterationsPerThread];

            ConcurrentRun.Run(threadCount, threadIndex =>
            {
                for (int i = 0; i < iterationsPerThread; i++)
                {
                    int index = threadIndex * iterationsPerThread + i;
                    instances[index] = container.Resolve<ITestService>();
                }
            });

            // All instances should be the same singleton
            var firstInstance = instances[0];
            Assert.IsNotNull(firstInstance);

            foreach (var instance in instances)
            {
                Assert.AreSame(firstInstance, instance);
            }
        }

        [Test]
        public void Resolve_Transient_ConcurrentAccess_CreatesDifferentInstances()
        {
            var builder = new ContainerBuilder();
            builder.Register<ITestService, TestService>(Lifetime.Transient);
            using var container = builder.Build();

            const int threadCount = 4;
            const int iterationsPerThread = 10;
            var instances = new ITestService[threadCount * iterationsPerThread];

            ConcurrentRun.Run(threadCount, threadIndex =>
            {
                for (int i = 0; i < iterationsPerThread; i++)
                {
                    int index = threadIndex * iterationsPerThread + i;
                    instances[index] = container.Resolve<ITestService>();
                }
            });

            // Verify all instances are not null
            foreach (var instance in instances)
            {
                Assert.IsNotNull(instance);
            }

            // Every resolve, on every thread, made its own instance (M09-67: a spot check of the
            // first against the last passed with most of the others shared).
            var distinct = new HashSet<ITestService>(instances);
            Assert.AreEqual(instances.Length, distinct.Count, "a transient resolve returned an instance another resolve also got");
        }

        [Test]
        public void TryResolve_ConcurrentAccess_DoesNotThrow()
        {
            var builder = new ContainerBuilder();
            builder.Register<ITestService, TestService>(Lifetime.Singleton);
            using var container = builder.Build();

            const int threadCount = 4;
            const int iterationsPerThread = 25;
            var successCount = 0;

            ConcurrentRun.Run(threadCount, worker =>
            {
                for (int i = 0; i < iterationsPerThread; i++)
                {
                    if (container.TryResolve<ITestService>(out _))
                    {
                        Interlocked.Increment(ref successCount);
                    }
                }
            });

            Assert.AreEqual(threadCount * iterationsPerThread, successCount);
        }

        [Test]
        public void IsRegistered_ConcurrentAccess_DoesNotThrow()
        {
            var builder = new ContainerBuilder();
            builder.Register<ITestService, TestService>(Lifetime.Singleton);
            using var container = builder.Build();

            const int threadCount = 4;
            const int iterationsPerThread = 25;
            var trueCount = 0;

            ConcurrentRun.Run(threadCount, worker =>
            {
                for (int i = 0; i < iterationsPerThread; i++)
                {
                    if (container.IsRegistered<ITestService>())
                    {
                        Interlocked.Increment(ref trueCount);
                    }
                }
            });
            Assert.AreEqual(threadCount * iterationsPerThread, trueCount);
        }

        private interface ITestService { }
        private class TestService : ITestService { }
    }
}
