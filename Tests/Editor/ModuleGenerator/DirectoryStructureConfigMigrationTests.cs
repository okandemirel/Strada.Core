using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Strada.Core.Editor.ModuleGenerator.Config;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Tests.ModuleGenerator
{
    /// <summary>
    /// CFG-02 on a real asset: an unstamped legacy config is converted on load and the
    /// result persists; a second load changes nothing; an ambiguous one is left alone.
    /// </summary>
    [TestFixture]
    public class DirectoryStructureConfigMigrationTests
    {
        const string TestPath = "Assets/StradaTest_DirectoryConfig.asset";
        string _originalPath;

        [SetUp]
        public void SetUp()
        {
            _originalPath = DirectoryStructureConfig.ConfigPath;
            DirectoryStructureConfig.ConfigPath = TestPath;
            DirectoryStructureConfig.ResetCache();
            AssetDatabase.DeleteAsset(TestPath);
        }

        [TearDown]
        public void TearDown()
        {
            DirectoryStructureConfig.ResetCache();
            AssetDatabase.DeleteAsset(TestPath);
            DirectoryStructureConfig.ConfigPath = _originalPath;
        }

        /// <summary>Writes an asset the way an older package version would have: no stamp, the given values.</summary>
        static void WriteUnstamped(List<FolderEntry> entries)
        {
            var asset = ScriptableObject.CreateInstance<DirectoryStructureConfig>();
            AssetDatabase.CreateAsset(asset, TestPath);
            using (var so = new SerializedObject(asset))
            {
                so.FindProperty("_schemaVersion").intValue = 0;
                var list = so.FindProperty("_folders");
                list.arraySize = entries.Count;
                for (int i = 0; i < entries.Count; i++)
                {
                    var el = list.GetArrayElementAtIndex(i);
                    el.FindPropertyRelative("Path").stringValue = entries[i].Path;
                    el.FindPropertyRelative("IsMandatory").boolValue = entries[i].IsMandatory;
                    el.FindPropertyRelative("IsOptional").boolValue = entries[i].IsOptional;
                    el.FindPropertyRelative("RequiredComponent").intValue = (int)entries[i].RequiredComponent;
                }
                so.ApplyModifiedPropertiesWithoutUndo();
            }
            AssetDatabase.SaveAssets();
            DirectoryStructureConfig.ResetCache();
        }

        [Test]
        public void LegacyAsset_IsMigratedOnLoad_AndStaysMigrated()
        {
            WriteUnstamped(DirectoryLayoutMigration.LegacyDefault());

            var config = DirectoryStructureConfig.GetOrCreateConfig();

            Assert.That(config.SchemaVersion, Is.EqualTo(ModuleLayout.SchemaVersion));
            Assert.That(config.PendingMigration, Is.Null);
            Assert.That(config.Folders.Single(e => e.Path == "Scripts/Models").RequiredComponent, Is.EqualTo(ComponentType.Model));
            Assert.That(config.Folders.Select(e => e.Path), Does.Not.Contain("Scripts/Signals"));

            // Second load through the cache: nothing changes.
            var again = DirectoryStructureConfig.GetOrCreateConfig();
            Assert.That(again, Is.SameAs(config));
            Assert.That(again.SchemaVersion, Is.EqualTo(ModuleLayout.SchemaVersion));

            // Reloaded from disk: the conversion was saved.
            DirectoryStructureConfig.ResetCache();
            var reloaded = AssetDatabase.LoadAssetAtPath<DirectoryStructureConfig>(TestPath);
            Assert.That(reloaded.SchemaVersion, Is.EqualTo(ModuleLayout.SchemaVersion));
            Assert.That(reloaded.Folders.Single(e => e.Path == "Scripts/Models").RequiredComponent, Is.EqualTo(ComponentType.Model));
            Assert.That(DirectoryLayoutMigration.Classify(reloaded.Folders, reloaded.SchemaVersion).Kind, Is.EqualTo(MigrationKind.UpToDate));
        }

        [Test]
        public void AmbiguousAsset_IsLeftUntouched_AndReported()
        {
            var custom = DirectoryLayoutMigration.LegacyDefault();
            custom.Single(e => e.Path == "Scripts/Models").Path = "Scripts/Domain";
            WriteUnstamped(custom);

            var config = DirectoryStructureConfig.GetOrCreateConfig();

            Assert.That(config.SchemaVersion, Is.EqualTo(0), "no stamp until someone decides");
            Assert.That(config.PendingMigration, Is.Not.Null);
            Assert.That((int)config.Folders.Single(e => e.Path == "Scripts/Domain").RequiredComponent, Is.EqualTo(6), "the stored value must not be reinterpreted");

            // The explicit decision path the window uses.
            config.Apply(DirectoryLayoutMigration.Convert(config.Folders, LayoutNumbering.Legacy));
            Assert.That(config.SchemaVersion, Is.EqualTo(ModuleLayout.SchemaVersion));
            Assert.That(config.Folders.Single(e => e.Path == "Scripts/Domain").RequiredComponent, Is.EqualTo(ComponentType.Model));
            Assert.That(config.PendingMigration, Is.Null);
        }

        [Test]
        public void FreshAsset_IsStamped()
        {
            var config = DirectoryStructureConfig.GetOrCreateConfig();
            Assert.That(config.SchemaVersion, Is.EqualTo(ModuleLayout.SchemaVersion));
            Assert.That(config.GetFoldersForModule(new Strada.Core.Editor.ModuleGenerator.Models.ComponentSelection()), Does.Contain("Scripts/Controllers"));
        }
    }
}
