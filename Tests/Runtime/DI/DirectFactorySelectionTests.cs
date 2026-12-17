using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// DI-06: the container picked a source-generated DirectFactory by the SERVICE key, so a
    /// generated factory that had claimed an interface for one implementation was used even
    /// when the user registered a different implementation for that interface. Selection is
    /// by implementation type now, which is what the generator also registers for.
    /// </summary>
    [TestFixture]
    public class DirectFactorySelectionTests
    {
        public interface IChoice { }
        public sealed class FirstChoice : IChoice { }
        public sealed class SecondChoice : IChoice { }

        private int _firstChoiceFactoryCalls;

        [SetUp]
        public void SetUp()
        {
            _firstChoiceFactoryCalls = 0;
            ClearAll();
        }

        [TearDown]
        public void TearDown() => ClearAll();

        private static void ClearAll()
        {
            DirectFactory<IChoice>.Clear();
            DirectFactory<FirstChoice>.Clear();
            DirectFactory<SecondChoice>.Clear();
        }

        /// <summary>Mirrors what the generated initializer emits for [AutoRegister] FirstChoice : IChoice.</summary>
        private void RegisterGeneratedFactoriesForFirstChoice()
        {
            DirectFactory<FirstChoice>.Register(_ => { _firstChoiceFactoryCalls++; return new FirstChoice(); });
            DirectFactory<IChoice>.Register(_ => { _firstChoiceFactoryCalls++; return new FirstChoice(); });
        }

        [Test]
        public void ExplicitRegistration_OfAnotherImplementation_WinsOverTheGeneratedFactory()
        {
            RegisterGeneratedFactoriesForFirstChoice();
            var builder = new ContainerBuilder();
            builder.Register<IChoice, SecondChoice>();
            using var container = builder.Build();

            var resolved = container.Resolve<IChoice>();

            Assert.IsInstanceOf<SecondChoice>(resolved, "Register<IChoice, SecondChoice>() must produce SecondChoice");
            Assert.AreEqual(0, _firstChoiceFactoryCalls, "FirstChoice's generated factory must not run");
        }

        [Test]
        public void GeneratedFactory_IsUsed_WhenItMatchesTheRegisteredImplementation()
        {
            RegisterGeneratedFactoriesForFirstChoice();
            var builder = new ContainerBuilder();
            builder.Register<IChoice, FirstChoice>();
            using var container = builder.Build();

            var resolved = container.Resolve<IChoice>();

            Assert.IsInstanceOf<FirstChoice>(resolved);
            Assert.AreEqual(1, _firstChoiceFactoryCalls, "the generated factory, not reflection, must construct FirstChoice");
        }

        [Test]
        public void GeneratedFactory_IsUsed_ForAConcreteRegistration()
        {
            RegisterGeneratedFactoriesForFirstChoice();
            var builder = new ContainerBuilder();
            builder.Register<FirstChoice>();
            using var container = builder.Build();

            container.Resolve<FirstChoice>();

            Assert.AreEqual(1, _firstChoiceFactoryCalls);
        }

        [Test]
        public void ClearDirectFactories_ClearsTheImplementationFactoryThatWasSelected()
        {
            RegisterGeneratedFactoriesForFirstChoice();
            var builder = new ContainerBuilder();
            builder.Register<IChoice, FirstChoice>();
            var container = (Container)builder.Build();
            container.Resolve<IChoice>();
            Assert.AreEqual(1, _firstChoiceFactoryCalls);

            container.ClearDirectFactories();
            container.Dispose();

            var rebuilt = new ContainerBuilder();
            rebuilt.Register<IChoice, FirstChoice>();
            using var second = rebuilt.Build();
            Assert.IsInstanceOf<FirstChoice>(second.Resolve<IChoice>());
            Assert.AreEqual(1, _firstChoiceFactoryCalls, "after ClearDirectFactories the container must fall back to reflection");
        }
    }
}
