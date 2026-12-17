using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Templates
{
    /// <summary>
    /// Provides menu items for creating Strada templates from the Project window.
    /// Context-aware template creation based on folder location.
    /// </summary>
    public static class StradaTemplateMenus
    {
        private const int MenuPriority = 80;

        [MenuItem("Assets/Create/Strada/System", false, MenuPriority)]
        public static void CreateSystem()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.System, "NewSystem");
        }

        [MenuItem("Assets/Create/Strada/Controller", false, MenuPriority + 1)]
        public static void CreateController()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.Controller, "NewController");
        }

        [MenuItem("Assets/Create/Strada/Service", false, MenuPriority + 2)]
        public static void CreateService()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.Service, "NewService");
        }

        [MenuItem("Assets/Create/Strada/Component", false, MenuPriority + 3)]
        public static void CreateComponent()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.Component, "NewComponent");
        }

        [MenuItem("Assets/Create/Strada/View", false, MenuPriority + 4)]
        public static void CreateView()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.View, "NewView");
        }

        [MenuItem("Assets/Create/Strada/Config (CD_)", false, MenuPriority + 5)]
        public static void CreateConfig()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.Config, "NewConfig");
        }

        [MenuItem("Assets/Create/Strada/Command", false, MenuPriority + 6)]
        public static void CreateCommand()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.Command, "NewCommand");
        }

        [MenuItem("Assets/Create/Strada/Event", false, MenuPriority + 7)]
        public static void CreateEvent()
        {
            CreateTemplateWithDialog(TemplateContextDetector.TemplateType.Event, "NewEvent");
        }

        [MenuItem("Assets/Create/Strada/Context-Aware Template...", false, MenuPriority + 20)]
        public static void CreateContextAwareTemplate()
        {
            // With nothing selected the file goes to Assets, as the per-type menu items do;
            // a null folder used to reach Path.Combine and fail after the window had closed
            // (M06-69).
            var folderPath = TemplateContextDetector.GetSelectedFolderPath();
            if (string.IsNullOrEmpty(folderPath))
            {
                folderPath = "Assets";
            }

            var templates = TemplateContextDetector.DetectContext(folderPath);

            if (templates.Count == 0)
            {
                EditorUtility.DisplayDialog(
                    "No Templates Available",
                    "No context-specific templates available for this location.",
                    "OK");
                return;
            }

            var window = ScriptableObject.CreateInstance<TemplateSelectionWindow>();
            window.Initialize(folderPath, templates);
            window.ShowUtility();
        }

        private static void CreateTemplateWithDialog(
            TemplateContextDetector.TemplateType templateType,
            string defaultName)
        {
            var folderPath = TemplateContextDetector.GetSelectedFolderPath();
            if (string.IsNullOrEmpty(folderPath))
            {
                folderPath = "Assets";
            }

            var window = ScriptableObject.CreateInstance<TemplateNameInputWindow>();
            window.Initialize(templateType, folderPath, defaultName);
            window.ShowUtility();
        }
    }

    /// <summary>
    /// Window for entering template name.
    /// </summary>
    public class TemplateNameInputWindow : EditorWindow
    {
        // Serialized so a domain reload while the window is open keeps its state; a reset
        // folder path made Create fail (M06-68).
        [SerializeField] private TemplateContextDetector.TemplateType _templateType;
        [SerializeField] private string _folderPath;
        [SerializeField] private string _className = "";
        private string _preview = "";

        public void Initialize(
            TemplateContextDetector.TemplateType templateType,
            string folderPath,
            string defaultName)
        {
            _templateType = templateType;
            _folderPath = folderPath;
            _className = defaultName;

            titleContent = new GUIContent($"Create {templateType}");
            minSize = new Vector2(400, 300);
            maxSize = new Vector2(600, 400);

            UpdatePreview();
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField($"Create New {_templateType}", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);

            EditorGUILayout.LabelField("Folder:", _folderPath, EditorStyles.miniLabel);
            EditorGUILayout.Space(5);

            EditorGUI.BeginChangeCheck();
            _className = EditorGUILayout.TextField("Class Name:", _className);
            if (EditorGUI.EndChangeCheck())
            {
                UpdatePreview();
            }

            EditorGUILayout.Space(10);

            var namespaceName = TemplateContextDetector.ExtractNamespace(_folderPath);
            EditorGUILayout.LabelField("Namespace:", namespaceName, EditorStyles.miniLabel);

            EditorGUILayout.Space(10);

            EditorGUILayout.LabelField("Preview:", EditorStyles.boldLabel);
            var previewStyle = new GUIStyle(EditorStyles.textArea)
            {
                wordWrap = true,
                fontSize = 10
            };

            var scrollHeight = position.height - 180;
            EditorGUILayout.TextArea(_preview, previewStyle, GUILayout.Height(scrollHeight));

            EditorGUILayout.Space(10);

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Cancel", GUILayout.Width(80)))
            {
                Close();
            }

            EditorGUI.BeginDisabledGroup(!StradaTemplates.IsValidClassName(_className));
            if (GUILayout.Button("Create", GUILayout.Width(80)))
            {
                // Closes only on success, so a failed create leaves the input to correct.
                if (CreateTemplate())
                    Close();
            }
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.EndHorizontal();
        }

        private void UpdatePreview()
        {
            if (string.IsNullOrWhiteSpace(_className))
            {
                _preview = "Enter a class name to see preview...";
                return;
            }

            if (!StradaTemplates.IsValidClassName(_className))
            {
                _preview = $"'{_className}' is not a valid C# identifier. Use letters, digits and " +
                           "underscores only, do not start with a digit, and do not use a C# keyword.";
                return;
            }

            var namespaceName = TemplateContextDetector.ExtractNamespace(_folderPath);
            _preview = StradaTemplates.GenerateTemplate(_templateType, _className, namespaceName);
        }

        private bool CreateTemplate()
        {
            if (string.IsNullOrWhiteSpace(_className))
                return false;

            return StradaTemplates.CreateFileFromTemplate(_templateType, _className, _folderPath);
        }
    }

    /// <summary>
    /// Window for selecting from context-aware templates.
    /// </summary>
    public class TemplateSelectionWindow : EditorWindow
    {
        // _templates is not serializable and comes back null after a domain reload; it is
        // rebuilt from the (serialized) folder instead of throwing in OnGUI (M06-68).
        [SerializeField] private string _folderPath;
        private System.Collections.Generic.List<TemplateContextDetector.TemplateInfo> _templates;
        [SerializeField] private int _selectedIndex;
        [SerializeField] private string _className = "NewClass";
        private string _preview = "";
        private Vector2 _scrollPosition;

        public void Initialize(
            string folderPath,
            System.Collections.Generic.List<TemplateContextDetector.TemplateInfo> templates)
        {
            _folderPath = folderPath;
            _templates = templates;
            _selectedIndex = 0;

            titleContent = new GUIContent("Create Strada Template");
            minSize = new Vector2(500, 400);
            maxSize = new Vector2(700, 600);

            UpdatePreview();
        }

        private void OnGUI()
        {
            if (_templates == null)
            {
                _templates = TemplateContextDetector.DetectContext(_folderPath);
                if (_selectedIndex >= _templates.Count) _selectedIndex = 0;
                UpdatePreview();
            }

            EditorGUILayout.Space(10);
            EditorGUILayout.LabelField("Context-Aware Template Creation", EditorStyles.boldLabel);
            EditorGUILayout.Space(5);

            EditorGUILayout.LabelField("Folder:", _folderPath, EditorStyles.miniLabel);

            var moduleName = TemplateContextDetector.ExtractModuleName(_folderPath);
            if (!string.IsNullOrEmpty(moduleName))
            {
                EditorGUILayout.LabelField("Module:", moduleName, EditorStyles.miniLabel);
            }

            EditorGUILayout.Space(10);

            EditorGUILayout.LabelField("Available Templates:", EditorStyles.boldLabel);

            EditorGUI.BeginChangeCheck();
            var templateNames = new string[_templates.Count];
            for (int i = 0; i < _templates.Count; i++)
            {
                templateNames[i] = _templates[i].Description;
            }
            _selectedIndex = EditorGUILayout.Popup("Template:", _selectedIndex, templateNames);
            if (EditorGUI.EndChangeCheck())
            {
                UpdatePreview();
            }

            EditorGUILayout.Space(5);

            EditorGUI.BeginChangeCheck();
            _className = EditorGUILayout.TextField("Class Name:", _className);
            if (EditorGUI.EndChangeCheck())
            {
                UpdatePreview();
            }

            EditorGUILayout.Space(10);

            EditorGUILayout.LabelField("Preview:", EditorStyles.boldLabel);
            var previewStyle = new GUIStyle(EditorStyles.textArea)
            {
                wordWrap = true,
                fontSize = 10
            };

            _scrollPosition = EditorGUILayout.BeginScrollView(_scrollPosition, GUILayout.Height(200));
            EditorGUILayout.TextArea(_preview, previewStyle, GUILayout.ExpandHeight(true));
            EditorGUILayout.EndScrollView();

            EditorGUILayout.Space(10);

            EditorGUILayout.BeginHorizontal();
            GUILayout.FlexibleSpace();

            if (GUILayout.Button("Cancel", GUILayout.Width(80)))
            {
                Close();
            }

            EditorGUI.BeginDisabledGroup(!StradaTemplates.IsValidClassName(_className));
            if (GUILayout.Button("Create", GUILayout.Width(80)))
            {
                if (CreateTemplate())
                    Close();
            }
            EditorGUI.EndDisabledGroup();

            EditorGUILayout.EndHorizontal();
        }

        private void UpdatePreview()
        {
            if (_templates == null || _templates.Count == 0 || _selectedIndex >= _templates.Count)
            {
                _preview = "No template selected.";
                return;
            }

            if (string.IsNullOrWhiteSpace(_className))
            {
                _preview = "Enter a class name to see preview...";
                return;
            }

            if (!StradaTemplates.IsValidClassName(_className))
            {
                _preview = $"'{_className}' is not a valid C# identifier. Use letters, digits and " +
                           "underscores only, do not start with a digit, and do not use a C# keyword.";
                return;
            }

            var template = _templates[_selectedIndex];
            var namespaceName = TemplateContextDetector.ExtractNamespace(_folderPath);
            _preview = StradaTemplates.GenerateTemplate(template.Type, _className, namespaceName);
        }

        private bool CreateTemplate()
        {
            if (_templates == null || _templates.Count == 0 || _selectedIndex >= _templates.Count)
                return false;

            if (string.IsNullOrWhiteSpace(_className))
                return false;

            var template = _templates[_selectedIndex];
            return StradaTemplates.CreateFileFromTemplate(template.Type, _className, _folderPath);
        }
    }
}
