using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// What one Build() may not do to another, and what Register() must still refuse. The
    /// cycle walk marks the registration objects instead of keeping its own sets, so two
    /// builds of one builder have to be kept apart; the cached type facts have to answer the
    /// open-generic question for every shape of open type, not only for IsGenericType ones.
    /// </summary>
    [TestFixture]
    public class BuildIsolationTests
    {
        private class Leaf { public int Value = 1; }
        private class Middle { public Middle(Leaf leaf) { } }
        private class Top { public Top(Middle middle) { } }

        private static ContainerBuilder AcyclicBuilder()
        {
            var builder = new ContainerBuilder();
            builder.Register<Leaf>(Lifetime.Transient);
            builder.Register<Middle>(Lifetime.Transient);
            builder.Register<Top>(Lifetime.Transient);
            return builder;
        }

        [Test]
        public void ConcurrentBuilds_OfOneBuilder_DoNotInventACircularDependency()
        {
            var builder = AcyclicBuilder();
            var failures = new List<Exception>();

            Parallel.For(0, 200, _ =>
            {
                try
                {
                    using var container = builder.Build();
                    Assert.That(container.Resolve<Top>(), Is.Not.Null);
                }
                catch (Exception e)
                {
                    lock (failures) failures.Add(e);
                }
            });

            Assert.That(failures, Is.Empty,
                failures.Count == 0 ? "" : "first failure: " + failures[0].Message);
        }

        [Test]
        public void RepeatedBuilds_OfOneBuilder_EachProduceAWorkingContainer()
        {
            var builder = AcyclicBuilder();
            for (int i = 0; i < 5; i++)
            {
                using var container = builder.Build();
                Assert.That(container.Resolve<Top>(), Is.Not.Null, $"build {i}");
            }
        }

        [Test]
        public void ACycleIsStillDetected_AfterAnEarlierCleanBuild()
        {
            var clean = AcyclicBuilder();
            clean.Build().Dispose();

            var cyclic = new ContainerBuilder();
            cyclic.Register<CycleA>(Lifetime.Transient);
            cyclic.Register<CycleB>(Lifetime.Transient);
            Assert.Throws<InvalidOperationException>(() => cyclic.Build());
        }

        private class CycleA { public CycleA(CycleB b) { } }
        private class CycleB { public CycleB(CycleA a) { } }

        [Test]
        public void AnArrayOfAnOpenGeneric_IsRefused()
        {
            var type = typeof(List<>).MakeArrayType();
            var builder = new ContainerBuilder();
            Assert.Throws<ArgumentException>(() => builder.Register(type, type));
        }

        [Test]
        public void ABareGenericParameter_IsRefused()
        {
            var type = typeof(List<>).GetGenericArguments()[0];
            var builder = new ContainerBuilder();
            Assert.Throws<ArgumentException>(() => builder.Register(type, type));
        }

        [Test]
        public void AnOpenGenericDefinition_IsStillRefused()
        {
            var type = typeof(List<>);
            var builder = new ContainerBuilder();
            Assert.Throws<ArgumentException>(() => builder.Register(type, type));
        }

        private class Box<T> { public T Value; }

        [Test]
        public void AClosedGeneric_IsStillAccepted()
        {
            var type = typeof(Box<int>);
            var builder = new ContainerBuilder();
            Assert.DoesNotThrow(() => builder.Register(type, type, Lifetime.Transient));
            using var container = builder.Build();
            Assert.That(container.Resolve(type), Is.InstanceOf<Box<int>>());
        }

        [Test]
        public void AnOpenGenericOfTheFixturesOwn_IsRefused()
        {
            var type = typeof(Box<>);
            var builder = new ContainerBuilder();
            Assert.Throws<ArgumentException>(() => builder.Register(type, type));
        }
    }
}
