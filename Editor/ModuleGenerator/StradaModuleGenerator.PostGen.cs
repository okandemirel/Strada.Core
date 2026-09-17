using System;
using System.IO;
using System.Linq;
using Strada.Core.Bootstrap;
using Strada.Core.Modules;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.ModuleGenerator
{
    /// <summary>
    /// Handles post-generation operations after script recompilation.
    /// </summary>
    [InitializeOnLoad]
    public static class ModuleGeneratorPostProcessor
    {
        static ModuleGeneratorPostProcessor()
        {
            EditorApplication.delayCall += ProcessPendingOperations;
        }

        [UnityEditor.Callbacks.DidReloadScripts]
        private static void OnScriptsReloaded()
        {
            EditorApplication.delayCall += ProcessPendingOperations;
        }

        private static void ProcessPendingOperations()
        {
            // This runs from [DidReloadScripts]/[InitializeOnLoad]; an escaping exception there
            // is reported without any indication of which module caused it, and would also stop
            // the second step from running.
            try
            {
                ProcessPendingModuleConfigAsset();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StradaGenerator] Failed to create pending ModuleConfig asset: {ex}");
            }

            try
            {
                ProcessPendingBootstrapperRegistration();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[StradaGenerator] Failed to register pending module in bootstrapper: {ex}");
            }
        }

        private static void ProcessPendingModuleConfigAsset()
        {
            var json = EditorPrefs.GetString("Strada_PendingModuleConfigAsset", "");
            if (string.IsNullOrEmpty(json)) return;

            var data = JsonUtility.FromJson<PendingModuleData>(json);
            if (data == null) return;

            EditorPrefs.DeleteKey("Strada_PendingModuleConfigAsset");

            var configType = FindType(data.ConfigClassName, data.Namespace);
            if (configType == null || !typeof(ModuleConfig).IsAssignableFrom(configType))
            {
                Debug.LogWarning($"[StradaGenerator] Could not find ModuleConfig type: {data.ConfigClassName}");
                return;
            }

            var configPath = $"{data.ModulePath}/Resources/Configs/{data.ModuleName}ModuleConfig.asset";

            var existingConfig = AssetDatabase.LoadAssetAtPath<ScriptableObject>(configPath);
            if (existingConfig != null)
            {
                Debug.Log($"[StradaGenerator] ModuleConfig asset already exists: {configPath}");
                return;
            }

            var configDir = Path.GetDirectoryName(configPath);
            if (!string.IsNullOrEmpty(configDir) && !Directory.Exists(configDir))
            {
                Directory.CreateDirectory(configDir);
            }

            var instance = ScriptableObject.CreateInstance(configType);
            AssetDatabase.CreateAsset(instance, configPath);
            AssetDatabase.SaveAssets();

            Debug.Log($"[StradaGenerator] Created ModuleConfig asset: {configPath}");

            EditorGUIUtility.PingObject(instance);
        }

        private static void ProcessPendingBootstrapperRegistration()
        {
            var json = EditorPrefs.GetString("Strada_PendingModuleRegistration", "");
            if (string.IsNullOrEmpty(json)) return;

            var data = JsonUtility.FromJson<PendingModuleData>(json);
            if (data == null) return;

            EditorPrefs.DeleteKey("Strada_PendingModuleRegistration");

            var bootstrapperGuids = AssetDatabase.FindAssets("t:GameBootstrapperConfig");
            if (bootstrapperGuids.Length == 0)
            {
                Debug.LogWarning("[StradaGenerator] No GameBootstrapperConfig found in project.");
                return;
            }

            var moduleConfigPath = $"{data.ModulePath}/Resources/Configs/{data.ModuleName}ModuleConfig.asset";
            var moduleConfig = AssetDatabase.LoadAssetAtPath<ModuleConfig>(moduleConfigPath);

            if (moduleConfig == null)
            {
                Debug.LogWarning($"[StradaGenerator] ModuleConfig not found at: {moduleConfigPath}");
                return;
            }

            foreach (var guid in bootstrapperGuids)
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                var bootstrapperConfig = AssetDatabase.LoadAssetAtPath<GameBootstrapperConfig>(path);

                if (bootstrapperConfig == null) continue;

                var serializedObj = new SerializedObject(bootstrapperConfig);
                var modulesProperty = serializedObj.FindProperty("_modules");

                if (modulesProperty == null)
                {
                    Debug.LogWarning("[StradaGenerator] Could not find _modules property on GameBootstrapperConfig");
                    continue;
                }

                var outcome = ModuleRegistration.Register(serializedObj, moduleConfig);
                switch (outcome)
                {
                    case ModuleRegistration.Outcome.AlreadyRegistered:
                        Debug.Log($"[StradaGenerator] Module already registered in: {path}");
                        break;
                    case ModuleRegistration.Outcome.Registered:
                        Debug.Log($"[StradaGenerator] Registered {data.ModuleName} module in: {path}");
                        break;
                    default:
                        Debug.LogError($"[StradaGenerator] Could not register {data.ModuleName} in {path}: the serialized layout of ModuleEntry is not the one this code expects ({outcome}).");
                        break;
                }
            }

            AssetDatabase.SaveAssets();
        }

        private static Type FindType(string typeName, string ns)
        {
            var fullName = $"{ns}.{typeName}";

            var assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (var assembly in assemblies)
            {
                try
                {
                    var type = assembly.GetType(fullName);
                    if (type != null)
                        return type;

                    // Simple-name fallback for the case where the namespace was not what the
                    // generator recorded. It must stay constrained to ModuleConfig: without the
                    // assignability test any unrelated class sharing the name wins, and the
                    // result is handed straight to ScriptableObject.CreateInstance.
                    type = assembly.GetTypes().FirstOrDefault(
                        t => t.Name == typeName && typeof(ModuleConfig).IsAssignableFrom(t));
                    if (type != null)
                        return type;
                }
                catch
                {
                }
            }

            return null;
        }
    }

    /// <summary>
    /// Adds a ModuleConfig to a GameBootstrapperConfig's module list through its serialized
    /// representation. The field names are those of <see cref="ModuleEntry"/> — <c>_config</c>
    /// and <c>_enabled</c> — and the assignment is verified before anything is applied. The
    /// previous code looked up <c>_moduleConfig</c> and <c>_priority</c>, neither of which
    /// exists, silently skipped both, grew the array by one empty entry and still reported
    /// "Registered" (ED-05).
    /// </summary>
    public static class ModuleRegistration
    {
        public enum Outcome { Registered, AlreadyRegistered, NoModulesProperty, NoConfigField, AssignmentFailed }

        public static Outcome Register(SerializedObject bootstrapperConfig, ModuleConfig moduleConfig)
        {
            var modulesProperty = bootstrapperConfig.FindProperty("_modules");
            if (modulesProperty == null || !modulesProperty.isArray)
                return Outcome.NoModulesProperty;

            for (int i = 0; i < modulesProperty.arraySize; i++)
            {
                var configProp = modulesProperty.GetArrayElementAtIndex(i).FindPropertyRelative("_config");
                if (configProp == null) return Outcome.NoConfigField;
                if (configProp.objectReferenceValue == moduleConfig) return Outcome.AlreadyRegistered;
            }

            int index = modulesProperty.arraySize;
            modulesProperty.arraySize++;
            var element = modulesProperty.GetArrayElementAtIndex(index);
            var newConfig = element.FindPropertyRelative("_config");
            var enabled = element.FindPropertyRelative("_enabled");
            if (newConfig == null || enabled == null)
            {
                modulesProperty.arraySize--;
                return Outcome.NoConfigField;
            }

            newConfig.objectReferenceValue = moduleConfig;
            enabled.boolValue = true;

            if (newConfig.objectReferenceValue != moduleConfig)
            {
                modulesProperty.arraySize--;
                return Outcome.AssignmentFailed;
            }

            bootstrapperConfig.ApplyModifiedProperties();
            return Outcome.Registered;
        }

    }
}
