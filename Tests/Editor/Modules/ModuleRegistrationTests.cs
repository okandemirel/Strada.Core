using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.Modules;
using Strada.Core.Editor.ModuleGenerator;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Modules
{
    /// <summary>
    /// ED-05: the module generator's registration step wrote to serialized fields that do
    /// not exist and reported "Registered" after adding an empty entry. It now goes through
    /// <see cref="ModuleRegistration"/>, which writes the real fields and verifies the write.
    /// </summary>
    [TestFixture]
    public class ModuleRegistrationTests
    {
        public class SampleModule : ModuleConfig { }

        GameBootstrapperConfig _config;
        SampleModule _module;

        [SetUp]
        public void SetUp()
        {
            _config = ScriptableObject.CreateInstance<GameBootstrapperConfig>();
            _module = ScriptableObject.CreateInstance<SampleModule>();
        }

        [TearDown]
        public void TearDown()
        {
            if (_config != null) Object.DestroyImmediate(_config);
            if (_module != null) Object.DestroyImmediate(_module);
        }

        [Test]
        public void Register_AddsAnEnabledEntryPointingAtTheModule()
        {
            using var serialized = new SerializedObject(_config);

            var outcome = ModuleRegistration.Register(serialized, _module);

            Assert.That(outcome, Is.EqualTo(ModuleRegistration.Outcome.Registered));
            Assert.That(_config.Modules, Has.Count.EqualTo(1));
            Assert.That(_config.Modules[0].Config, Is.SameAs(_module));
            Assert.That(_config.Modules[0].Enabled, Is.True);
        }

        [Test]
        public void Register_Twice_ReportsAlreadyRegisteredAndAddsNothing()
        {
            using var serialized = new SerializedObject(_config);
            ModuleRegistration.Register(serialized, _module);

            var outcome = ModuleRegistration.Register(serialized, _module);

            Assert.That(outcome, Is.EqualTo(ModuleRegistration.Outcome.AlreadyRegistered));
            Assert.That(_config.Modules, Has.Count.EqualTo(1));
        }

        [Test]
        public void Register_OnAnObjectWithoutAModuleList_RefusesWithoutWriting()
        {
            using var serialized = new SerializedObject(_module);

            var outcome = ModuleRegistration.Register(serialized, _module);

            Assert.That(outcome, Is.EqualTo(ModuleRegistration.Outcome.NoModulesProperty));
            Assert.That(serialized.hasModifiedProperties, Is.False);
        }
    }
}
