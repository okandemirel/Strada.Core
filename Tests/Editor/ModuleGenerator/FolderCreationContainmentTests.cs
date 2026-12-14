using NUnit.Framework;
using Strada.Core.Editor.ModuleGenerator.Pipeline.Steps;

namespace Strada.Core.Editor.Tests.ModuleGenerator
{
    /// <summary>
    /// Codex review of M06-01: the folder step ran before either guarded file writer and
    /// created every folder unchecked, so a configured folder of "../../../Outside" made a
    /// directory outside Assets. Every folder is now checked before any is created.
    /// </summary>
    [TestFixture]
    public class FolderCreationContainmentTests
    {
        private const string Target = "Assets/Modules";
        private const string Module = "Assets/Modules/CombatModule";

        [Test]
        public void AConfiguredFolderThatClimbsOutOfAssets_IsFound()
        {
            var outside = FolderCreationStep.FindFolderOutsideAssets(Target, Module, new[] { "Scripts", "../../../Outside" });
            Assert.That(outside, Is.EqualTo(Module + "/../../../Outside"));
        }

        [Test]
        public void ATargetOutsideAssets_IsFound()
        {
            Assert.That(FolderCreationStep.FindFolderOutsideAssets("Outside", "Outside/CombatModule", new[] { "Scripts" }),
                Is.EqualTo("Outside"));
        }

        [Test]
        public void FoldersInsideAssets_PassIncludingNestedOnes()
        {
            Assert.That(FolderCreationStep.FindFolderOutsideAssets(Target, Module, new[] { "Scripts", "Art/Textures", "Scripts/../Data" }),
                Is.Null);
        }
    }
}
