using System.IO;
using NUnit.Framework;
using Strada.Core.Editor.Templates;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Templates
{
    /// <summary>
    /// Faz 14 rows on the Assets/Create templates:
    /// M06-14 (the config template was not a ConfigData, so hot reload never watched it),
    /// M06-16 (the namespace ignored the asmdef's rootNamespace and turned the Assets folder
    /// itself into `namespace Assets`), M06-68 (keyword class names passed; every CD_ in the
    /// name was stripped from the menu path).
    /// </summary>
    [TestFixture]
    public class TemplateNamingTests
    {
        string _tempFolder;

        [TearDown]
        public void TearDown()
        {
            if (_tempFolder != null && Directory.Exists(_tempFolder))
                Directory.Delete(_tempFolder, true);
            _tempFolder = null;
        }

        [TestCase("class")]
        [TestCase("event")]
        public void AKeyword_IsNotAValidClassName(string name)
        {
            Assert.That(StradaTemplates.IsValidClassName(name), Is.False);
        }

        [Test]
        public void ConfigTemplate_DerivesFromConfigData_SoHotReloadWatchesIt()
        {
            var source = StradaTemplates.GenerateConfig("Enemy", "Game.Enemies");

            Assert.That(source, Does.Contain("public class CD_Enemy : ConfigData"));
            Assert.That(source, Does.Not.Contain(": ScriptableObject"));
        }

        [Test]
        public void ConfigTemplate_StripsOnlyTheLeadingPrefixForTheMenuPath()
        {
            var source = StradaTemplates.GenerateConfig("CD_Wave_CD_Spawn", "Game");

            Assert.That(source, Does.Contain("menuName = \"Strada/Config/Wave_CD_Spawn\""));
        }

        [Test]
        public void TheAssetsFolderItself_DoesNotBecomeANamespace()
        {
            Assert.That(TemplateContextDetector.ExtractNamespace("Assets"), Is.Not.EqualTo("Assets"));
        }

        [Test]
        public void AFolderUnderAnAsmdefWithARootNamespace_UsesThatNamespace()
        {
            _tempFolder = Path.Combine("Assets", "StradaFaz14NsTemp");
            var inner = Path.Combine(_tempFolder, "Scripts", "Services");
            Directory.CreateDirectory(inner);
            File.WriteAllText(Path.Combine(_tempFolder, "Faz14Ns.asmdef"),
                "{ \"name\": \"Faz14Ns\", \"rootNamespace\": \"Studio.Game.Inventory\" }");

            Assert.That(TemplateContextDetector.ExtractNamespace(inner.Replace('\\', '/')),
                Is.EqualTo("Studio.Game.Inventory"));
        }
    }
}
