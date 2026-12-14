using NUnit.Framework;
using Strada.Core.Editor.ModuleGenerator;

namespace Strada.Core.Editor.Tests.ModuleGenerator
{
    /// <summary>
    /// B10 (M06-01): FileGenerationStep compared Path.GetFullPath (backslashes on Windows)
    /// with Application.dataPath (always forward slashes), so every generated .cs file on
    /// Windows was "outside the project". Both sides are now canonicalised by one helper.
    /// The separator is a parameter so the Windows case runs on any host.
    /// </summary>
    [TestFixture]
    public class AssetsPathContainmentTests
    {
        private const string WindowsDataPath = "C:/Proj/Assets";

        [Test]
        public void Windows_BackslashPathUnderAForwardSlashDataPath_IsInside()
        {
            Assert.That(StradaModuleGenerator.IsPathInsideRoot(@"C:\Proj\Assets\Modules\Combat\CombatService.cs", WindowsDataPath, '\\'), Is.True);
        }

        [Test]
        public void Windows_DriveLetterCaseDoesNotMatter()
        {
            Assert.That(StradaModuleGenerator.IsPathInsideRoot(@"c:\Proj\Assets\Modules\A.cs", WindowsDataPath, '\\'), Is.True);
        }

        [Test]
        public void Windows_ASiblingThatSharesThePrefix_IsOutside()
        {
            Assert.That(StradaModuleGenerator.IsPathInsideRoot(@"C:\Proj\AssetsEvil\A.cs", WindowsDataPath, '\\'), Is.False);
            Assert.That(StradaModuleGenerator.IsPathInsideRoot(@"C:\Proj\Other\A.cs", WindowsDataPath, '\\'), Is.False);
        }

        [Test]
        public void Unix_InsideAndSibling()
        {
            Assert.That(StradaModuleGenerator.IsPathInsideRoot("/proj/Assets/Modules/A.cs", "/proj/Assets", '/'), Is.True);
            Assert.That(StradaModuleGenerator.IsPathInsideRoot("/proj/AssetsEvil/A.cs", "/proj/Assets", '/'), Is.False);
            Assert.That(StradaModuleGenerator.IsPathInsideRoot("/proj/assets/A.cs", "/proj/Assets", '/'), Is.False, "case-sensitive off Windows");
        }

        [Test]
        public void IsInsideAssetsFolder_OnThisHost()
        {
            Assert.That(StradaModuleGenerator.IsInsideAssetsFolder("Assets/Modules/A.cs"), Is.True);
            Assert.That(StradaModuleGenerator.IsInsideAssetsFolder("AssetsEvil/A.cs"), Is.False);
            Assert.That(StradaModuleGenerator.IsInsideAssetsFolder("Assets/../../A.cs"), Is.False);
        }
    }
}
