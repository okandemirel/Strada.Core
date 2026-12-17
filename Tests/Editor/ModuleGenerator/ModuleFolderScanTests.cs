using System.IO;
using System.Linq;
using NUnit.Framework;
using Strada.Core.Editor.ModuleGenerator;
using Strada.Core.Editor.Validation;

namespace Strada.Core.Editor.Tests.ModuleGenerator
{
    /// <summary>
    /// M06-27: the structure validator stripped every "Module" out of a folder name and
    /// looked only at the top level of Scripts/. M10-76 / M06-27: discovery and validation
    /// were pinned to Assets/Modules although the generator's target path is a setting.
    /// </summary>
    [TestFixture]
    public class ModuleFolderScanTests
    {
        string _root;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "StradaFaz14Modules_" + System.Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }

        [Test]
        public void OnlyTheModuleSuffixIsStripped()
        {
            var module = Path.Combine(_root, "ModuleLoaderModule");
            Directory.CreateDirectory(Path.Combine(module, "Scripts"));
            File.WriteAllText(Path.Combine(module, "ModuleLoader.asmdef"), "{}");

            var issues = ModuleStructureValidator.ValidateModule(module).ToList();

            Assert.That(issues.Where(i => i.Message.Contains("assembly definition")), Is.Empty,
                string.Join("\n", issues.Select(i => i.Message)));
        }

        [Test]
        public void AnUnknownNestedFolderUnderScripts_IsReported()
        {
            var module = Path.Combine(_root, "PlayerModule");
            Directory.CreateDirectory(Path.Combine(module, "Scripts", "Data", "Legacy"));
            File.WriteAllText(Path.Combine(module, "Player.asmdef"), "{}");

            var issues = ModuleStructureValidator.ValidateModule(module).ToList();

            Assert.That(issues.Any(i => i.Message.Contains("Scripts/Data/Legacy")), Is.True,
                string.Join("\n", issues.Select(i => i.Message)));
        }

        [Test]
        public void ModuleRoots_IncludeTheConfiguredTargetPath()
        {
            var roots = ModuleDiscovery.ModuleRoots("Assets/Game/Features/");

            Assert.That(roots, Does.Contain("Assets/Modules"));
            Assert.That(roots, Does.Contain("Assets/Game/Features"));
        }

        [Test]
        public void ModuleRoots_DoNotRepeatTheDefault()
        {
            Assert.That(ModuleDiscovery.ModuleRoots("Assets/Modules"), Is.EqualTo(new[] { "Assets/Modules" }));
        }
    }
}
