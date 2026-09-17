using System;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// The container registers CLOSED generic types — IService&lt;int&gt; → Service&lt;int&gt; — like
    /// any other type. It has no open-generic support (no IService&lt;&gt; → Service&lt;&gt;), and
    /// the test that used to be named "OpenGeneric" only ever exercised the closed case (QA-01).
    /// </summary>
    [TestFixture]
    public class ClosedGenericRegistrationTests
    {
        public interface IService<T> { T Value { get; } }
        public class IntService : IService<int> { public int Value => 42; }
        public class Service<T> : IService<T> { public T Value => default; }

        [Test]
        public void Resolve_ClosedGeneric_ReturnsTheRegisteredImplementation()
        {
            var builder = new ContainerBuilder();
            builder.Register<IService<int>, IntService>();
            using var container = builder.Build();

            var instance = container.Resolve<IService<int>>();

            Assert.That(instance, Is.InstanceOf<IntService>());
            Assert.That(instance.Value, Is.EqualTo(42));
        }

        [Test]
        public void TwoClosedInstantiations_AreIndependentRegistrations()
        {
            var builder = new ContainerBuilder();
            builder.Register<IService<int>, Service<int>>();
            builder.Register<IService<string>, Service<string>>();
            using var container = builder.Build();

            Assert.That(container.Resolve<IService<int>>(), Is.InstanceOf<Service<int>>());
            Assert.That(container.Resolve<IService<string>>(), Is.InstanceOf<Service<string>>());
            Assert.That(container.IsRegistered<IService<float>>(), Is.False, "a closed type that was not registered stays unregistered");
        }

        [Test]
        public void OpenGenericDefinition_IsRefusedAtRegistration()
        {
            var builder = new ContainerBuilder();

            var ex = Assert.Throws<ArgumentException>(() => builder.RegisterInstance(typeof(IService<>), new IntService()));
            Assert.That(ex.Message, Does.Contain("open generic").IgnoreCase);
        }
    }
}
