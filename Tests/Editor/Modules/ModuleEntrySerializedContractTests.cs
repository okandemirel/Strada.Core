using NUnit.Framework;
using Strada.Core.Bootstrap;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Modules
{
    /// <summary>
    /// The serialized field names that editor tooling writes to when it registers a module
    /// in a GameBootstrapperConfig. The module generator's post-generation step looked up
    /// <c>_moduleConfig</c> and <c>_priority</c> on each entry, neither of which exists
    /// (the fields are <c>_config</c> and <c>_enabled</c>; priority lives on the config),
    /// silently skipped the assignment and still logged "Registered". Any code that
    /// addresses these entries through SerializedProperty has to agree with this test.
    /// </summary>
    [TestFixture]
    public class ModuleEntrySerializedContractTests
    {
        GameBootstrapperConfig _config;
        SerializedObject _serialized;
        SerializedProperty _modules;

        [SetUp]
        public void SetUp()
        {
            _config = ScriptableObject.CreateInstance<GameBootstrapperConfig>();
            _serialized = new SerializedObject(_config);
            _modules = _serialized.FindProperty("_modules");
        }

        [TearDown]
        public void TearDown()
        {
            _serialized?.Dispose();
            if (_config != null) Object.DestroyImmediate(_config);
        }

        [Test]
        public void ModulesArray_IsSerializedUnderThatName()
        {
            Assert.That(_modules, Is.Not.Null, "GameBootstrapperConfig no longer serializes '_modules'");
            Assert.That(_modules.isArray, Is.True);
        }

        [Test]
        public void ModuleEntry_SerializesConfigAndEnabled()
        {
            _modules.arraySize = 1;
            var entry = _modules.GetArrayElementAtIndex(0);

            Assert.That(entry.FindPropertyRelative("_config"), Is.Not.Null, "ModuleEntry._config missing");
            Assert.That(entry.FindPropertyRelative("_config").propertyType, Is.EqualTo(SerializedPropertyType.ObjectReference));
            Assert.That(entry.FindPropertyRelative("_enabled"), Is.Not.Null, "ModuleEntry._enabled missing");
            Assert.That(entry.FindPropertyRelative("_enabled").propertyType, Is.EqualTo(SerializedPropertyType.Boolean));
        }

        [Test]
        public void ModuleEntry_DoesNotSerializeTheNamesTheGeneratorUsedToWrite()
        {
            _modules.arraySize = 1;
            var entry = _modules.GetArrayElementAtIndex(0);

            Assert.That(entry.FindPropertyRelative("_moduleConfig"), Is.Null, "'_moduleConfig' exists again; keep this test and the generator in step");
            Assert.That(entry.FindPropertyRelative("_priority"), Is.Null, "'_priority' exists again; priority is read from the ModuleConfig");
        }
    }
}
