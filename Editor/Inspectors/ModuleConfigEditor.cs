using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using Strada.Core.Modules;

namespace Strada.Core.Editor.Inspectors
{
    /// <summary>
    /// Custom editor for ModuleConfig ScriptableObjects.
    /// Provides a Quantum 3-style interface with system discovery and reorderable lists.
    /// </summary>
    [CustomEditor(typeof(ModuleConfig), true)]
    public class ModuleConfigEditor : UnityEditor.Editor
    {
        private SerializedProperty _moduleNameProp;
        private SerializedProperty _priorityProp;
        private SerializedProperty _enabledProp;
        private SerializedProperty _systemsProp;
        private SerializedProperty _servicesProp;
        private SerializedProperty _dependenciesProp;

        private ReorderableList _systemsList;
        private ReorderableList _servicesList;
        private ReorderableList _dependenciesList;

        private bool _showSystems = true;
        private bool _showServices = true;
        private bool _showDependencies = true;

        private static readonly Color EnabledColor = new Color(0.3f, 0.8f, 0.3f, 1f);
        private static readonly Color DisabledColor = new Color(0.8f, 0.3f, 0.3f, 1f);

        private void OnEnable()
        {
            _moduleNameProp = serializedObject.FindProperty("_moduleName");
            _priorityProp = serializedObject.FindProperty("_priority");
            _enabledProp = serializedObject.FindProperty("_enabled");
            _systemsProp = serializedObject.FindProperty("_systems");
            _servicesProp = serializedObject.FindProperty("_services");
            _dependenciesProp = serializedObject.FindProperty("_dependencies");

            SetupSystemsList();
            SetupServicesList();
            SetupDependenciesList();
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            DrawModuleHeader();
            EditorGUILayout.Space(10);

            DrawBasicSettings();
            EditorGUILayout.Space(10);

            DrawSystemsSection();
            EditorGUILayout.Space(10);

            DrawServicesSection();
            EditorGUILayout.Space(10);

            DrawDependenciesSection();
            EditorGUILayout.Space(10);

            DrawCustomConfiguration();

            serializedObject.ApplyModifiedProperties();
        }

        private static void DrawColoredBox(Color color)
        {
            var previousColor = GUI.color;
            GUI.color = color;
            GUILayout.Box("", GUILayout.Width(10), GUILayout.Height(EditorGUIUtility.singleLineHeight));
            GUI.color = previousColor;
        }

        // Not DrawHeader: that name hid Editor.DrawHeader (M07-67).
        private void DrawModuleHeader()
        {
            var moduleConfig = target as ModuleConfig;
            if (moduleConfig == null)
            {
                EditorGUILayout.HelpBox("Target is not a ModuleConfig.", MessageType.Error);
                return;
            }

            EditorGUILayout.BeginHorizontal(EditorStyles.helpBox);

            DrawColoredBox(moduleConfig.Enabled ? EnabledColor : DisabledColor);

            EditorGUILayout.LabelField(moduleConfig.ModuleName, EditorStyles.boldLabel);

            GUILayout.FlexibleSpace();

            EditorGUILayout.LabelField($"Priority: {moduleConfig.Priority}", EditorStyles.miniLabel, GUILayout.Width(80));

            EditorGUILayout.EndHorizontal();
        }

        private void DrawBasicSettings()
        {
            EditorGUILayout.LabelField("Module Settings", EditorStyles.boldLabel);
            EditorGUI.indentLevel++;

            EditorGUILayout.PropertyField(_moduleNameProp, new GUIContent("Name"));
            EditorGUILayout.PropertyField(_priorityProp, new GUIContent("Priority", "Lower values initialize first"));
            EditorGUILayout.PropertyField(_enabledProp, new GUIContent("Enabled"));

            EditorGUI.indentLevel--;
        }

        private void DrawSystemsSection()
        {
            EditorGUILayout.BeginHorizontal();
            _showSystems = EditorGUILayout.Foldout(_showSystems, $"Systems ({_systemsProp.arraySize})", true, EditorStyles.foldoutHeader);

            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Discover", EditorStyles.miniButton, GUILayout.Width(70)))
            {
                DiscoverSystems();
            }

            if (GUILayout.Button("+", EditorStyles.miniButtonRight, GUILayout.Width(25)))
            {
                AppendBlankElement(_systemsProp);
            }

            EditorGUILayout.EndHorizontal();

            if (_showSystems)
            {
                _systemsList.DoLayoutList();
            }
        }

        private void DrawServicesSection()
        {
            _showServices = DrawFoldoutListSection("Services", _servicesProp, _servicesList, _showServices,
                () => AppendBlankElement(_servicesProp));
        }

        private void DrawDependenciesSection()
        {
            _showDependencies = DrawFoldoutListSection("Dependencies", _dependenciesProp, _dependenciesList, _showDependencies,
                ShowAddDependencyMenu);
        }

        private static bool DrawFoldoutListSection(string label, SerializedProperty arrayProp, ReorderableList list, bool foldout, Action add)
        {
            EditorGUILayout.BeginHorizontal();
            foldout = EditorGUILayout.Foldout(foldout, $"{label} ({arrayProp.arraySize})", true, EditorStyles.foldoutHeader);

            GUILayout.FlexibleSpace();

            if (GUILayout.Button("+", EditorStyles.miniButtonRight, GUILayout.Width(25)))
            {
                add();
            }

            EditorGUILayout.EndHorizontal();

            if (foldout)
            {
                list.DoLayoutList();
            }

            return foldout;
        }

        /// <summary>
        /// Appends an entry that does not repeat the last one. arraySize++ copies the last
        /// element into the new slot, so "+" added the last system or service again (M07-67):
        /// its type names, texts and references are cleared and it starts enabled.
        /// </summary>
        private static void AppendBlankElement(SerializedProperty arrayProp)
        {
            arrayProp.arraySize++;
            var element = arrayProp.GetArrayElementAtIndex(arrayProp.arraySize - 1);
            var end = element.GetEndProperty();
            var child = element.Copy();
            for (bool more = child.Next(true); more && !SerializedProperty.EqualContents(child, end); more = child.Next(true))
            {
                if (child.propertyType == SerializedPropertyType.String) child.stringValue = "";
                else if (child.propertyType == SerializedPropertyType.ObjectReference) child.objectReferenceValue = null;
                else if (child.propertyType == SerializedPropertyType.Boolean && child.name == "_enabled") child.boolValue = true;
            }
        }

        /// <summary>
        /// "+" on Dependencies: a menu of the other ModuleConfig assets. An empty slot is not
        /// an option: ModuleConfig.OnValidate strips null dependencies, so it vanished, and a
        /// copied slot duplicated the last dependency (M07-67).
        /// </summary>
        private void ShowAddDependencyMenu()
        {
            var self = target as ModuleConfig;
            var menu = new GenericMenu();
            foreach (var guid in AssetDatabase.FindAssets("t:ModuleConfig"))
            {
                var config = AssetDatabase.LoadAssetAtPath<ModuleConfig>(AssetDatabase.GUIDToAssetPath(guid));
                if (config == null || config == self) continue;

                if (HasDependency(config))
                {
                    menu.AddDisabledItem(new GUIContent($"{config.ModuleName} (already added)"));
                }
                else
                {
                    var dependency = config;
                    menu.AddItem(new GUIContent(config.ModuleName), false, () => AddDependency(dependency));
                }
            }

            if (menu.GetItemCount() == 0)
                menu.AddDisabledItem(new GUIContent("No other ModuleConfig assets"));
            menu.ShowAsContext();
        }

        private bool HasDependency(ModuleConfig config)
        {
            for (int i = 0; i < _dependenciesProp.arraySize; i++)
            {
                if (_dependenciesProp.GetArrayElementAtIndex(i).objectReferenceValue == config)
                    return true;
            }
            return false;
        }

        private void AddDependency(ModuleConfig config)
        {
            serializedObject.Update();
            _dependenciesProp.arraySize++;
            _dependenciesProp.GetArrayElementAtIndex(_dependenciesProp.arraySize - 1).objectReferenceValue = config;
            serializedObject.ApplyModifiedProperties();
        }

        private void DrawCustomConfiguration()
        {
            var iterator = serializedObject.GetIterator();
            iterator.NextVisible(true);

            var knownProperties = new HashSet<string>
            {
                "_moduleName", "_priority", "_enabled", "_systems", "_services", "_dependencies", "m_Script"
            };

            bool hasCustomProperties = false;
            while (iterator.NextVisible(false))
            {
                if (!knownProperties.Contains(iterator.name))
                {
                    if (!hasCustomProperties)
                    {
                        EditorGUILayout.LabelField("Custom Configuration", EditorStyles.boldLabel);
                        hasCustomProperties = true;
                    }
                    EditorGUILayout.PropertyField(iterator, true);
                }
            }
        }

        private void SetupSystemsList()
        {
            _systemsList = new ReorderableList(serializedObject, _systemsProp, true, true, false, true);

            _systemsList.drawHeaderCallback = rect =>
            {
                var col1 = new Rect(rect.x, rect.y, 18, rect.height);
                var col2 = new Rect(col1.xMax + 4, rect.y, rect.width - 180, rect.height);
                var col3 = new Rect(col2.xMax + 4, rect.y, 85, rect.height);
                var col4 = new Rect(col3.xMax + 4, rect.y, 40, rect.height);

                EditorGUI.LabelField(col1, "");
                EditorGUI.LabelField(col2, "System Type");
                EditorGUI.LabelField(col3, "Phase");
                EditorGUI.LabelField(col4, "Order");
            };

            _systemsList.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                var element = _systemsProp.GetArrayElementAtIndex(index);
                rect.y += 2;
                rect.height = EditorGUIUtility.singleLineHeight;
                EditorGUI.PropertyField(rect, element, GUIContent.none);
            };

            _systemsList.elementHeightCallback = index =>
            {
                var element = _systemsProp.GetArrayElementAtIndex(index);
                var descProp = element.FindPropertyRelative("_description");
                bool hasDescription = !string.IsNullOrEmpty(descProp.stringValue);
                return EditorGUIUtility.singleLineHeight + (hasDescription ? EditorGUIUtility.singleLineHeight : 0) + 4;
            };
        }

        private void SetupServicesList()
        {
            _servicesList = CreateSimpleReorderableList(_servicesProp, "Interface → Implementation [Lifetime]");
        }

        private void SetupDependenciesList()
        {
            _dependenciesList = CreateSimpleReorderableList(_dependenciesProp, "Module Dependencies");
        }

        private ReorderableList CreateSimpleReorderableList(SerializedProperty property, string headerLabel)
        {
            var list = new ReorderableList(serializedObject, property, true, true, false, true);

            list.drawHeaderCallback = rect =>
            {
                EditorGUI.LabelField(rect, headerLabel);
            };

            list.drawElementCallback = (rect, index, isActive, isFocused) =>
            {
                var element = property.GetArrayElementAtIndex(index);
                rect.y += 2;
                rect.height = EditorGUIUtility.singleLineHeight;
                EditorGUI.PropertyField(rect, element, GUIContent.none);
            };

            return list;
        }

        private void DiscoverSystems()
        {
            var moduleConfig = target as ModuleConfig;
            var moduleName = moduleConfig.ModuleName;

            RuntimeSystemDiscovery.Refresh();

            var discoveredSystems = new List<Strada.Core.Modules.SystemInfo>();
            foreach (var system in RuntimeSystemDiscovery.DiscoverSystems(moduleName))
            {
                discoveredSystems.Add(system);
            }

            // No system names this module: every discovered system is offered one by one, but
            // not through "Add All", which put other modules' systems into this one (M10-58).
            bool showingOtherModules = discoveredSystems.Count == 0;
            if (showingOtherModules)
            {
                foreach (var system in RuntimeSystemDiscovery.DiscoverSystems())
                {
                    discoveredSystems.Add(system);
                }
            }

            if (discoveredSystems.Count == 0)
            {
                EditorUtility.DisplayDialog("No Systems Found",
                    "No systems were discovered. Make sure your systems:\n\n" +
                    "1. Inherit from SystemBase\n" +
                    "2. Are marked with [StradaSystem] attribute\n" +
                    "3. Are in a loaded assembly",
                    "OK");
                return;
            }

            var menu = new GenericMenu();

            if (showingOtherModules)
            {
                menu.AddDisabledItem(new GUIContent($"No systems name module '{moduleName}'; all systems are listed"));
            }
            else
            {
                menu.AddItem(new GUIContent("Add All Discovered Systems"), false, () =>
                {
                    AddDiscoveredSystems(discoveredSystems);
                });
            }

            menu.AddSeparator("");

            foreach (var system in discoveredSystems)
            {
                var systemCopy = system;
                var existing = HasSystem(system.Type);
                var shownName = showingOtherModules && !string.IsNullOrEmpty(system.Module)
                    ? $"{system.Type.Name} [{system.Module}]"
                    : system.Type.Name;
                var menuLabel = existing ?
                    $"✓ {shownName} (already added)" :
                    shownName;

                if (!existing)
                {
                    menu.AddItem(new GUIContent(menuLabel), false, () =>
                    {
                        AddDiscoveredSystem(systemCopy);
                    });
                }
                else
                {
                    menu.AddDisabledItem(new GUIContent(menuLabel));
                }
            }

            menu.ShowAsContext();
        }

        private bool HasSystem(System.Type type)
        {
            for (int i = 0; i < _systemsProp.arraySize; i++)
            {
                var element = _systemsProp.GetArrayElementAtIndex(i);
                var typeProp = element.FindPropertyRelative("_systemType");
                var assemblyQualifiedName = typeProp.FindPropertyRelative("_assemblyQualifiedName").stringValue;
                if (assemblyQualifiedName == type.AssemblyQualifiedName)
                {
                    return true;
                }
            }
            return false;
        }

        private void AddDiscoveredSystems(List<Strada.Core.Modules.SystemInfo> systems)
        {
            Undo.RecordObject(target, "Add Discovered Systems");
            int added = 0;
            foreach (var system in systems)
            {
                if (!HasSystem(system.Type))
                {
                    AddDiscoveredSystemInternal(system);
                    added++;
                }
            }
            serializedObject.ApplyModifiedProperties();

            EditorUtility.DisplayDialog("Systems Added",
                $"Added {added} systems to the module configuration.",
                "OK");
        }

        private void AddDiscoveredSystem(Strada.Core.Modules.SystemInfo system)
        {
            Undo.RecordObject(target, "Add Discovered System");
            AddDiscoveredSystemInternal(system);
            serializedObject.ApplyModifiedProperties();
        }

        private void AddDiscoveredSystemInternal(Strada.Core.Modules.SystemInfo system)
        {
            _systemsProp.arraySize++;
            var newElement = _systemsProp.GetArrayElementAtIndex(_systemsProp.arraySize - 1);

            var typeProp = newElement.FindPropertyRelative("_systemType");
            typeProp.FindPropertyRelative("_assemblyQualifiedName").stringValue = system.Type.AssemblyQualifiedName;

            newElement.FindPropertyRelative("_phase").enumValueIndex = (int)system.Phase;
            newElement.FindPropertyRelative("_order").intValue = system.Order;
            newElement.FindPropertyRelative("_category").stringValue = system.Category;
            newElement.FindPropertyRelative("_description").stringValue = system.Description;
            newElement.FindPropertyRelative("_enabled").boolValue = true;
        }
    }
}
