using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Strada.Core.Editor.Validation;
using Strada.Core.Modules;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Validation
{
    /// <summary>
    /// M06-60: duplicates were found by reference only (two assets with one module name
    /// passed), a null Dependencies list threw, and the Systems list was never checked.
    /// </summary>
    [TestFixture]
    public class ModuleValidationServiceTests
    {
        public class SampleModule : ModuleConfig
        {
            public void Set(string moduleName, List<ModuleConfig> dependencies = null, List<SystemEntry> systems = null)
            {
                _moduleName = moduleName;
                _dependencies = dependencies;
                if (systems != null) _systems = systems;
            }
        }

        readonly List<Object> _created = new List<Object>();

        SampleModule Make(string moduleName)
        {
            var m = ScriptableObject.CreateInstance<SampleModule>();
            m.Set(moduleName, new List<ModuleConfig>());
            _created.Add(m);
            return m;
        }

        [TearDown]
        public void TearDown()
        {
            ModuleValidationService.ClearCache();
            foreach (var o in _created) if (o != null) Object.DestroyImmediate(o);
            _created.Clear();
        }

        [Test]
        public void TwoAssetsWithOneModuleName_AreReportedAsDuplicates()
        {
            var a = Make("Player");
            var b = Make("Player");

            var results = ModuleValidationService.CheckForDuplicates(new List<ModuleConfig> { a, b });

            Assert.That(results, Has.Count.EqualTo(1));
            Assert.That(results[0].IsValid, Is.False);
        }

        [Test]
        public void ANullDependencyList_DoesNotThrow()
        {
            var a = Make("Player");
            a.Set("Player", null);

            Assert.DoesNotThrow(() => ModuleValidationService.ValidateDependencyGraph(new List<ModuleConfig> { a }));
        }

        [Test]
        public void ASystemEntryWithNoType_IsAWarning()
        {
            var a = Make("Player");
            a.Set("Player", new List<ModuleConfig>(), new List<SystemEntry> { new SystemEntry() });

            var result = ModuleValidationService.ValidateModule(a);

            Assert.That(result.Warnings.Any(w => w.Contains("System entry")), Is.True, string.Join("\n", result.Warnings));
        }
    }
}
