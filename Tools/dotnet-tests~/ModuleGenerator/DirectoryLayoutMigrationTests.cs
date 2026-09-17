using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Strada.Core.Editor.ModuleGenerator.Config;

namespace Strada.Core.DotnetTests.ModuleGenerator
{
    /// <summary>
    /// CFG-02: an unversioned config is converted only when its entries are exactly a
    /// list this package once wrote as its default. Anything else is reported, not guessed.
    /// </summary>
    [TestFixture]
    public class DirectoryLayoutMigrationTests
    {
        static int Value(MigrationResult r, string path) => (int)r.Entries.Single(e => e.Path == path).RequiredComponent;

        [Test]
        public void LegacyDefault_IsRenumbered()
        {
            var r = DirectoryLayoutMigration.Classify(DirectoryLayoutMigration.LegacyDefault(), 0);

            Assert.That(r.Kind, Is.EqualTo(MigrationKind.Migrated));
            Assert.That(r.Recognised, Is.EqualTo(LayoutNumbering.Legacy));
            Assert.That(Value(r, "Scripts/Models"), Is.EqualTo((int)ComponentType.Model), "6 → 7");
            Assert.That(Value(r, "Editor"), Is.EqualTo((int)ComponentType.EditorScripts), "17 → 18");
            Assert.That(Value(r, "Scripts/Controllers"), Is.EqualTo((int)ComponentType.Controller), "values below 6 are untouched");
            Assert.That(r.Entries.Select(e => e.Path), Does.Not.Contain("Scripts/Signals"), "the Signals folder is dropped");
        }

        [Test]
        public void Schema1Defaults_KeepValuesAndDropCommands()
        {
            foreach (var known in new[] { DirectoryLayoutMigration.Schema1DefaultA(), DirectoryLayoutMigration.Schema1DefaultB() })
            {
                var r = DirectoryLayoutMigration.Classify(known, 0);
                Assert.That(r.Kind, Is.EqualTo(MigrationKind.Migrated));
                Assert.That(r.Recognised, Is.EqualTo(LayoutNumbering.Schema1));
                Assert.That(Value(r, "Scripts/Models"), Is.EqualTo((int)ComponentType.Model));
                Assert.That(r.Entries.Select(e => e.Path), Does.Not.Contain("Scripts/Commands").And.Not.Contain("Scripts/Signals"));
                Assert.That(r.Entries.Select(e => (int)e.RequiredComponent), Does.Not.Contain(ModuleLayout.ReservedCommandsValue));
            }
        }

        [Test]
        public void CurrentDefault_IsUpToDate()
        {
            var r = DirectoryLayoutMigration.Classify(ModuleLayout.DefaultEntries(), 0);
            Assert.That(r.Kind, Is.EqualTo(MigrationKind.UpToDate));
            Assert.That(DirectoryLayoutMigration.Matches(r.Entries, ModuleLayout.DefaultEntries()), Is.True, "untouched");
        }

        [Test]
        public void StampedSchema2_IsUpToDateWhateverTheEntries()
        {
            var custom = new List<FolderEntry> { new FolderEntry { Path = "Src", IsMandatory = true } };
            var r = DirectoryLayoutMigration.Classify(custom, 2);
            Assert.That(r.Kind, Is.EqualTo(MigrationKind.UpToDate));
        }

        [Test]
        public void StampedSchema1_IsConvertedWithoutGuessing()
        {
            var custom = DirectoryLayoutMigration.Schema1DefaultB();
            custom.Single(e => e.Path == "Scripts/Models").Path = "Scripts/Domain";
            var r = DirectoryLayoutMigration.Classify(custom, 1);
            Assert.That(r.Kind, Is.EqualTo(MigrationKind.Migrated));
            Assert.That(Value(r, "Scripts/Domain"), Is.EqualTo((int)ComponentType.Model));
        }

        [TestCaseSource(nameof(AmbiguousFixtures))]
        public void AnUnversionedListThatIsNotAKnownDefault_IsAmbiguousAndUntouched(string label, List<FolderEntry> stored)
        {
            var before = stored.Select(e => (e.Path, (int)e.RequiredComponent, e.IsMandatory, e.IsOptional)).ToList();

            var r = DirectoryLayoutMigration.Classify(stored, 0);

            Assert.That(r.Kind, Is.EqualTo(MigrationKind.Ambiguous), label);
            Assert.That(r.Recognised, Is.Null);
            Assert.That(r.Entries.Select(e => (e.Path, (int)e.RequiredComponent, e.IsMandatory, e.IsOptional)), Is.EqualTo(before), "nothing may change");
            Assert.That(r.Notes[0], Does.Contain("Migrate Directory Config"));
        }

        static IEnumerable<TestCaseData> AmbiguousFixtures()
        {
            var customPath = DirectoryLayoutMigration.LegacyDefault();
            customPath.Single(e => e.Path == "Scripts/Models").Path = "Scripts/Domain";
            yield return new TestCaseData("custom path", customPath);

            var missing = DirectoryLayoutMigration.Schema1DefaultB();
            missing.RemoveAll(e => e.Path == "Scripts/Views");
            yield return new TestCaseData("missing entry", missing);

            var extra = DirectoryLayoutMigration.LegacyDefault();
            extra.Add(new FolderEntry { Path = "Scripts/StateMachines", RequiredComponent = (ComponentType)6 });
            yield return new TestCaseData("extra entry", extra);

            var reordered = DirectoryLayoutMigration.Schema1DefaultA();
            (reordered[1], reordered[2]) = (reordered[2], reordered[1]);
            yield return new TestCaseData("reordered", reordered);
        }

        [Test]
        public void Convert_WithAnExplicitNumbering_AppliesIt()
        {
            var custom = DirectoryLayoutMigration.LegacyDefault();
            custom.Single(e => e.Path == "Scripts/Models").Path = "Scripts/Domain";

            var asLegacy = DirectoryLayoutMigration.Convert(custom, LayoutNumbering.Legacy);
            Assert.That(Value(asLegacy, "Scripts/Domain"), Is.EqualTo((int)ComponentType.Model));

            var asSchema1 = DirectoryLayoutMigration.Convert(custom, LayoutNumbering.Schema1);
            Assert.That(asSchema1.Entries.Select(e => e.Path), Does.Not.Contain("Scripts/Domain"), "under schema 1 the stored 6 means Commands, which is dropped");
        }

        [Test]
        public void Describe_ShowsBothReadings()
        {
            Assert.That(DirectoryLayoutMigration.Describe(6, LayoutNumbering.Legacy), Is.EqualTo("Model"));
            Assert.That(DirectoryLayoutMigration.Describe(6, LayoutNumbering.Schema1), Is.EqualTo("Commands (removed)"));
            Assert.That(DirectoryLayoutMigration.Describe(17, LayoutNumbering.Legacy), Is.EqualTo("EditorScripts"));
            Assert.That(DirectoryLayoutMigration.Describe(17, LayoutNumbering.Schema1), Is.EqualTo("EditorTests"));
        }
    }
}
