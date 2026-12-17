using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.ModuleGenerator.Config
{
    /// <summary>
    /// Shows an unclassifiable directory config entry by entry — the stored value, and what
    /// it means under each numbering — and applies the numbering the user confirms. The
    /// package never guesses this on its own (CFG-02).
    /// </summary>
    public class DirectoryLayoutMigrationWindow : EditorWindow
    {
        private DirectoryStructureConfig _config;
        private Vector2 _scroll;

        public static void Open(DirectoryStructureConfig config)
        {
            if (config == null || config.PendingMigration == null) return;
            var window = GetWindow<DirectoryLayoutMigrationWindow>(true, "Strada — Directory Layout Migration");
            window._config = config;
            window.minSize = new Vector2(640, 360);
            window.Show();
        }

        private void OnGUI()
        {
            if (_config == null || _config.PendingMigration == null)
            {
                EditorGUILayout.HelpBox("Nothing to migrate.", MessageType.Info);
                if (GUILayout.Button("Close")) Close();
                return;
            }

            EditorGUILayout.HelpBox(
                "This directory layout config was saved before the component numbering was stamped, and its " +
                "entries are not one of the package's default lists, so the stored numbers cannot be interpreted " +
                "automatically. Pick the numbering the asset was written under; nothing changes until you do.",
                MessageType.Warning);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            GUILayout.Label("Path", EditorStyles.boldLabel, GUILayout.Width(220));
            GUILayout.Label("Stored", EditorStyles.boldLabel, GUILayout.Width(60));
            GUILayout.Label("If legacy (before Aug 2026)", EditorStyles.boldLabel, GUILayout.Width(180));
            GUILayout.Label("If schema 1", EditorStyles.boldLabel, GUILayout.Width(160));
            EditorGUILayout.EndHorizontal();

            foreach (var entry in _config.Folders)
            {
                int value = (int)entry.RequiredComponent;
                EditorGUILayout.BeginHorizontal();
                GUILayout.Label(entry.Path ?? "", GUILayout.Width(220));
                GUILayout.Label(entry.IsMandatory ? "mandatory" : entry.IsOptional ? "optional" : value.ToString(), GUILayout.Width(60));
                GUILayout.Label(entry.IsMandatory || entry.IsOptional ? "-" : DirectoryLayoutMigration.Describe(value, LayoutNumbering.Legacy), GUILayout.Width(180));
                GUILayout.Label(entry.IsMandatory || entry.IsOptional ? "-" : DirectoryLayoutMigration.Describe(value, LayoutNumbering.Schema1), GUILayout.Width(160));
                EditorGUILayout.EndHorizontal();
            }
            EditorGUILayout.EndScrollView();

            EditorGUILayout.Space(8);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("Values are legacy (before 15 Aug 2026)"))
                ApplyAs(LayoutNumbering.Legacy);
            if (GUILayout.Button("Values are schema 1 (15 Aug 2026 or later)"))
                ApplyAs(LayoutNumbering.Schema1);
            if (GUILayout.Button("Decide later", GUILayout.Width(110)))
                Close();
            EditorGUILayout.EndHorizontal();
        }

        private void ApplyAs(LayoutNumbering numbering)
        {
            var result = DirectoryLayoutMigration.Convert(_config.Folders, numbering);
            _config.Apply(result);
            Debug.Log($"[Strada] Directory layout config migrated as {numbering}:\n  {string.Join("\n  ", result.Notes)}");
            Close();
        }
    }
}
