using System;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.Modules;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Modules
{
    /// <summary>
    /// DI-02: ModuleConfig.Install registered the asset under the base ModuleConfig type, so
    /// a service could not ask for its own module's config, and whichever module installed
    /// last won the shared key.
    /// </summary>
    [TestFixture]
    public class ModuleConfigRegistrationTests
    {
        public class InventoryModuleConfig : ModuleConfig { }
        public class AudioModuleConfig : ModuleConfig { }

        private InventoryModuleConfig _inventory;
        private AudioModuleConfig _audio;

        [SetUp]
        public void SetUp()
        {
            _inventory = ScriptableObject.CreateInstance<InventoryModuleConfig>();
            _audio = ScriptableObject.CreateInstance<AudioModuleConfig>();
        }

        [TearDown]
        public void TearDown()
        {
            UnityEngine.Object.DestroyImmediate(_inventory);
            UnityEngine.Object.DestroyImmediate(_audio);
        }

        [Test]
        public void EachModule_IsResolvableByItsOwnType()
        {
            var builder = new ContainerBuilder();
            var modules = new ModuleBuilder(builder);
            _inventory.Install(modules);
            _audio.Install(modules);
            using var container = builder.Build();

            Assert.That(container.Resolve<InventoryModuleConfig>(), Is.SameAs(_inventory));
            Assert.That(container.Resolve<AudioModuleConfig>(), Is.SameAs(_audio));
        }

        [Test]
        public void TwoAssetsOfTheSameModuleType_IsAnError_NotASilentReplacement()
        {
            var second = ScriptableObject.CreateInstance<InventoryModuleConfig>();
            try
            {
                var modules = new ModuleBuilder(new ContainerBuilder());
                _inventory.Install(modules);

                Assert.Throws<InvalidOperationException>(() => second.Install(modules));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void RuntimeTypedRegisterInstance_RejectsAMismatchedInstance()
        {
            var builder = new ContainerBuilder();

            Assert.Throws<ArgumentException>(() => builder.RegisterInstance(typeof(AudioModuleConfig), _inventory));
        }
    }
}
