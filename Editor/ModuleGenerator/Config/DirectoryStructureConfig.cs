using System.Collections.Generic;
using System.IO;
using Strada.Core.Editor.ModuleGenerator.Models;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.ModuleGenerator.Config
{
    /// <summary>
    /// A project's module folder layout: the entries of <see cref="ModuleLayout"/>, editable
    /// per project, plus the schema stamp that says which numbering the stored component
    /// values use. Loading an asset written under an older numbering runs
    /// <see cref="DirectoryLayoutMigration"/>; an asset it cannot classify is left untouched
    /// and reported through <see cref="PendingMigration"/> (CFG-02).
    /// </summary>
    public class DirectoryStructureConfig : ScriptableObject
    {
        // Tests point this at a throw-away asset.
        internal static string ConfigPath = "Assets/Editor/StradaDirectoryConfig.asset";

        // Zero for assets written before the stamp existed (Unity leaves a missing field at
        // its default), so an unstamped asset is recognisable as such.
        [SerializeField] private int _schemaVersion;
        [SerializeField] private List<FolderEntry> _folders = ModuleLayout.DefaultEntries();

        public int SchemaVersion => _schemaVersion;
        public IReadOnlyList<FolderEntry> Folders => _folders;

        /// <summary>Set when the stored entries could not be classified; null otherwise.</summary>
        public MigrationResult PendingMigration { get; private set; }

        private static DirectoryStructureConfig _instance;

        /// <summary>Forgets the cached instance so the next call loads from disk again.</summary>
        internal static void ResetCache() => _instance = null;

        public static DirectoryStructureConfig GetOrCreateConfig()
        {
            if (_instance != null)
                return _instance;

            _instance = AssetDatabase.LoadAssetAtPath<DirectoryStructureConfig>(ConfigPath);

            if (_instance == null)
            {
                var guids = AssetDatabase.FindAssets("t:DirectoryStructureConfig");
                if (guids.Length > 0)
                {
                    var path = AssetDatabase.GUIDToAssetPath(guids[0]);
                    _instance = AssetDatabase.LoadAssetAtPath<DirectoryStructureConfig>(path);
                }
            }

            if (_instance == null)
            {
                _instance = CreateInstance<DirectoryStructureConfig>();
                _instance._schemaVersion = ModuleLayout.SchemaVersion;

                var directory = Path.GetDirectoryName(ConfigPath);
                if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
                    Directory.CreateDirectory(directory);

                AssetDatabase.CreateAsset(_instance, ConfigPath);
                AssetDatabase.SaveAssets();
                return _instance;
            }

            _instance.EnsureMigrated();
            return _instance;
        }

        /// <summary>
        /// The entries to derive a preview from without creating the asset: the loaded
        /// config's, or the defaults.
        /// </summary>
        internal static IReadOnlyList<FolderEntry> CurrentEntries()
        {
            if (_instance != null) return _instance._folders;
            var loaded = AssetDatabase.LoadAssetAtPath<DirectoryStructureConfig>(ConfigPath);
            return loaded != null ? loaded._folders : ModuleLayout.DefaultEntries();
        }

        private void EnsureMigrated()
        {
            var result = DirectoryLayoutMigration.Classify(_folders, _schemaVersion);
            switch (result.Kind)
            {
                case MigrationKind.UpToDate:
                    if (_schemaVersion != ModuleLayout.SchemaVersion)
                    {
                        _schemaVersion = ModuleLayout.SchemaVersion;
                        Save();
                    }
                    break;
                case MigrationKind.Migrated:
                    Apply(result);
                    Debug.Log($"[Strada] Directory layout config migrated to schema {ModuleLayout.SchemaVersion}:\n  {string.Join("\n  ", result.Notes)}");
                    break;
                case MigrationKind.Ambiguous:
                    PendingMigration = result;
                    Debug.LogWarning($"[Strada] Directory layout config at '{AssetDatabase.GetAssetPath(this)}' needs a decision: {result.Notes[0]}");
                    if (!Application.isBatchMode)
                        EditorApplication.delayCall += () => DirectoryLayoutMigrationWindow.Open(this);
                    break;
            }
        }

        /// <summary>Stores <paramref name="result"/>'s entries and stamps the schema.</summary>
        internal void Apply(MigrationResult result)
        {
            _folders = result.Entries;
            _schemaVersion = ModuleLayout.SchemaVersion;
            PendingMigration = null;
            Save();
        }

        private void Save()
        {
            EditorUtility.SetDirty(this);
            AssetDatabase.SaveAssetIfDirty(this);
        }

        [MenuItem("Strada/Module Generator/Migrate Directory Config")]
        private static void OpenMigration()
        {
            var config = GetOrCreateConfig();
            if (config.PendingMigration == null)
            {
                EditorUtility.DisplayDialog("Strada", $"The directory layout config is at schema {config.SchemaVersion}; nothing to migrate.", "OK");
                return;
            }
            DirectoryLayoutMigrationWindow.Open(config);
        }

        /// <summary>Every folder to create for <paramref name="components"/>, from this project's entries.</summary>
        public List<string> GetFoldersForModule(ComponentSelection components) =>
            ModuleLayout.FoldersFor(_folders, components);

        /// <summary>The folder <paramref name="type"/>'s files go into, from this project's entries.</summary>
        public string FolderFor(ComponentType type) => ModuleLayout.FolderFor(type, _folders);
    }
}
