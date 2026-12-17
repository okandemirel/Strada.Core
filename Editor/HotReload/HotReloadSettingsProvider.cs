using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.HotReload
{
    /// <summary>
    /// Settings provider for hot reload configuration in Project Settings.
    /// </summary>
    public class HotReloadSettingsProvider : SettingsProvider
    {
        // Experimental: see the Hot Reload section of Documentation~/Debugging.md.
        // Under Preferences, not Project Settings: the switches live in EditorPrefs, so they are
        // per user and shared by every project on the machine (M07-57).
        internal const string SettingsPath = "Preferences/Strada/Hot Reload (Experimental)";
        
        public HotReloadSettingsProvider(string path, SettingsScope scope)
            : base(path, scope) { }
        
        public override void OnGUI(string searchContext)
        {
            EditorGUILayout.Space(10);
            
            EditorGUILayout.LabelField("Hot Reload Settings (Experimental)", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);
            
            EditorGUILayout.HelpBox(
                "Experimental. Hot Reload watches only ConfigData assets whose name starts with CD_, " +
                "saved during Play Mode. ModuleConfig assets are not watched. Only editor-side " +
                "IConfigDependentService listeners are notified, and nothing in the package registers one, " +
                "so a runtime service is not told about a change.",
                MessageType.Warning);
            
            EditorGUILayout.Space(10);

            var enabled = EditorGUILayout.Toggle(
                new GUIContent("Enable Hot Reload", "When enabled, config changes during Play Mode will be automatically applied."),
                HotReloadManager.IsEnabled);
            
            if (enabled != HotReloadManager.IsEnabled)
            {
                HotReloadManager.IsEnabled = enabled;
            }
            
            EditorGUILayout.Space(5);

            var notifications = EditorGUILayout.Toggle(
                new GUIContent("Show Notifications", "Display console messages when configs are reloaded."),
                HotReloadManager.NotificationsEnabled);
            
            if (notifications != HotReloadManager.NotificationsEnabled)
            {
                HotReloadManager.NotificationsEnabled = notifications;
            }
            
            EditorGUILayout.Space(15);

            EditorGUILayout.LabelField("Status", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);
            
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.Toggle("Play Mode Active", Application.isPlaying);
                EditorGUILayout.Toggle("Processing", HotReloadManager.IsProcessing);
                EditorGUILayout.IntField("Pending Changes", HotReloadManager.PendingChangeCount);
            }

            var lastState = HotReloadManager.LastReloadState;
            if (lastState.HasActivity)
            {
                EditorGUILayout.Space(10);
                EditorGUILayout.LabelField("Last Reload", EditorStyles.boldLabel);
                
                using (new EditorGUI.DisabledScope(true))
                {
                    EditorGUILayout.TextField("Config", lastState.LastConfigPath ?? "None");
                    EditorGUILayout.TextField("Time", lastState.LastReloadTime.ToString("HH:mm:ss"));
                    
                    var statusColor = lastState.WasSuccessful ? Color.green : Color.red;
                    var prevColor = GUI.color;
                    GUI.color = statusColor;
                    EditorGUILayout.TextField("Status", lastState.WasSuccessful ? "Success" : "Failed");
                    GUI.color = prevColor;
                    
                    if (!lastState.WasSuccessful && !string.IsNullOrEmpty(lastState.ErrorMessage))
                    {
                        EditorGUILayout.HelpBox(lastState.ErrorMessage, MessageType.Error);
                    }
                }
            }
            
            EditorGUILayout.Space(15);

            EditorGUILayout.LabelField("Dependency Tracking", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);
            
            var dependencyMap = HotReloadManager.GetDependencyMap();
            if (dependencyMap.Count == 0)
            {
                EditorGUILayout.HelpBox(
                    "No services have registered for config change notifications yet. " +
                    "Services can register using HotReloadManager.RegisterDependentService<TConfig>().",
                    MessageType.Info);
            }
            else
            {
                foreach (var kvp in dependencyMap)
                {
                    EditorGUILayout.LabelField($"  {kvp.Key.Name}", $"{kvp.Value} service(s)");
                }
            }
            
            EditorGUILayout.Space(15);

            EditorGUILayout.LabelField("Actions", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);
            
            EditorGUILayout.BeginHorizontal();
            
            GUI.enabled = HotReloadManager.PendingChangeCount > 0;
            if (GUILayout.Button("Clear Pending Changes", GUILayout.Width(150)))
            {
                HotReloadManager.ClearPendingChanges();
            }
            GUI.enabled = true;
            
            EditorGUILayout.EndHorizontal();
        }
        
        [SettingsProvider]
        public static SettingsProvider CreateSettingsProvider()
        {
            return new HotReloadSettingsProvider(SettingsPath, SettingsScope.User)
            {
                keywords = new HashSet<string>(new[] { "Strada", "Hot Reload", "Config", "Live", "Reload" })
            };
        }
    }
}
