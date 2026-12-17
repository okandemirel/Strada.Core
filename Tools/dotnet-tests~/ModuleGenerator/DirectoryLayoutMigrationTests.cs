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

        // --- frozen fixtures ------------------------------------------------------------------
        // M08-25: the inputs below are literal copies of what the package wrote to disk in
        // each era, not calls to DirectoryLayoutMigration's own lists. A change to one of those
        // lists would otherwise move the input and the expectation together and every test here
        // would still pass while real assets on disk stopped being recognised.

        static FolderEntry E(string path, int component = 0, bool mandatory = false, bool optional = false) =>
            new FolderEntry { Path = path, RequiredComponent = (ComponentType)component, IsMandatory = mandatory, IsOptional = optional };

        /// <summary>The default list as written before d14df0e (bc24697), legacy numbering.</summary>
        static List<FolderEntry> FrozenLegacy() => new List<FolderEntry>
        {
            E("Scripts", mandatory: true),
            E("Scripts/Interfaces", 3), E("Scripts/Services", 4), E("Scripts/Controllers", 5),
            E("Scripts/Models", 6), E("Scripts/Views", 7), E("Scripts/Systems", 8), E("Scripts/Components", 9),
            E("Scripts/Events", 13), E("Scripts/Signals", 14),
            E("Scripts/Data/UnityObjects", 11), E("Scripts/Data/ValueObjects", 12),
            E("Editor", 17),
            E("Resources/Configs", optional: true), E("Resources/Prefabs", optional: true),
            E("Tests/Runtime", 15), E("Tests/Editor", 16),
            E("Scenes", optional: true),
        };

        /// <summary>The default list written by d14df0e, schema-1 numbering.</summary>
        static List<FolderEntry> FrozenSchema1A() => new List<FolderEntry>
        {
            E("Scripts", mandatory: true),
            E("Scripts/Interfaces", 3), E("Scripts/Services", 4), E("Scripts/Controllers", 5), E("Scripts/Commands", 6),
            E("Scripts/Models", 7), E("Scripts/Views", 8), E("Scripts/Systems", 9), E("Scripts/Components", 10),
            E("Scripts/Events", 14), E("Scripts/Signals", 15),
            E("Scripts/Data/UnityObjects", 12), E("Scripts/Data/ValueObjects", 13),
            E("Editor", 18),
            E("Resources/Configs", optional: true), E("Resources/Prefabs", optional: true),
            E("Tests/Runtime", 16), E("Tests/Editor", 17),
            E("Scenes", optional: true),
        };

        /// <summary>The default list written by 29e08c9, schema-1 numbering.</summary>
        static List<FolderEntry> FrozenSchema1B() => new List<FolderEntry>
        {
            E("Scripts", mandatory: true),
            E("Scripts/Interfaces", 3), E("Scripts/Services", 4), E("Scripts/Controllers", 5), E("Scripts/Commands", 6),
            E("Scripts/Models", 7), E("Scripts/Views", 8), E("Scripts/Systems", 9), E("Scripts/Components", 10),
            E("Scripts/Events", 14), E("Scripts/Signals", 15),
            E("Scripts/Data/UnityObjects", 12), E("Scripts/Data/ValueObjects", 13),
            E("Scripts/Editor", 18),
            E("Tests/Runtime", 16), E("Tests/Editor", 17),
            E("Art/Models", optional: true), E("Art/Textures", optional: true), E("Art/Materials", optional: true), E("Art/Prefabs", optional: true),
            E("Prefabs", optional: true), E("Resources", optional: true), E("Scriptables", optional: true), E("Settings", optional: true),
            E("Sprites", optional: true), E("Audio", optional: true), E("Scenes", optional: true),
        };

        [Test]
        public void KnownDefaults_AreExactlyTheListsThatWereShipped()
        {
            Assert.That(DirectoryLayoutMigration.Matches(DirectoryLayoutMigration.LegacyDefault(), FrozenLegacy()), Is.True, "LegacyDefault() changed");
            Assert.That(DirectoryLayoutMigration.Matches(DirectoryLayoutMigration.Schema1DefaultA(), FrozenSchema1A()), Is.True, "Schema1DefaultA() changed");
            Assert.That(DirectoryLayoutMigration.Matches(DirectoryLayoutMigration.Schema1DefaultB(), FrozenSchema1B()), Is.True, "Schema1DefaultB() changed");
        }

        [Test]
        public void LegacyDefault_IsRenumbered()
        {
            var r = DirectoryLayoutMigration.Classify(FrozenLegacy(), 0);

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
            foreach (var known in new[] { FrozenSchema1A(), FrozenSchema1B() })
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
            var custom = FrozenSchema1B();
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
            var customPath = FrozenLegacy();
            customPath.Single(e => e.Path == "Scripts/Models").Path = "Scripts/Domain";
            yield return new TestCaseData("custom path", customPath);

            var missing = FrozenSchema1B();
            missing.RemoveAll(e => e.Path == "Scripts/Views");
            yield return new TestCaseData("missing entry", missing);

            var extra = FrozenLegacy();
            extra.Add(new FolderEntry { Path = "Scripts/StateMachines", RequiredComponent = (ComponentType)6 });
            yield return new TestCaseData("extra entry", extra);

            var reordered = FrozenSchema1A();
            (reordered[1], reordered[2]) = (reordered[2], reordered[1]);
            yield return new TestCaseData("reordered", reordered);
        }

        [Test]
        public void Convert_WithAnExplicitNumbering_AppliesIt()
        {
            var custom = FrozenLegacy();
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
