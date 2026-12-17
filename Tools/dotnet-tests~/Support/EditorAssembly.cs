using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace Strada.Core.DotnetTests.Support
{
    /// <summary>
    /// Loads the package's Editor assembly, as Unity built it, into this process so the
    /// Assets/Create templates (StradaTemplates) can be rendered here and compiled against
    /// the real framework. Only string-building code is invoked; UnityEditor is loaded for
    /// metadata, never initialised. Reports a missing toolchain as an ignored test.
    /// </summary>
    public static class EditorAssembly
    {
        private static Assembly _editor;
        private static List<string> _probe;
        private static bool _resolverInstalled;

        public static Assembly Load()
        {
            if (_editor != null) return _editor;

            var bench = Environment.GetEnvironmentVariable("STRADA_BENCH_DIR");
            if (string.IsNullOrEmpty(bench) || !Directory.Exists(Path.Combine(bench, "Library", "ScriptAssemblies")))
                FrameworkReferences.Missing("STRADA_BENCH_DIR is not set to a host project with Library/ScriptAssemblies; editor templates not checked.");

            var editorDir = Environment.GetEnvironmentVariable("UNITY_EDITOR_DIR");
            if (string.IsNullOrEmpty(editorDir))
            {
                var unity = Environment.GetEnvironmentVariable("UNITY");
                if (!string.IsNullOrEmpty(unity))
                {
                    var dir = Path.GetDirectoryName(unity);
                    if (dir != null && Path.GetFileName(dir) == "MacOS") dir = Path.GetDirectoryName(dir);
                    editorDir = dir;
                }
            }
            if (string.IsNullOrEmpty(editorDir) || !Directory.Exists(editorDir))
                FrameworkReferences.Missing("UNITY_EDITOR_DIR (or UNITY) does not point at a Unity installation; editor templates not checked.");

            _probe = FrameworkReferences.ProbeDirectories(bench, editorDir).Where(Directory.Exists).ToList();
            // Once per process: a load that fails below leaves _editor null, so every later
            // call comes back here, and each used to add another resolver (M08-58).
            if (!_resolverInstalled)
            {
                _resolverInstalled = true;
                AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
                {
                    var name = new AssemblyName(args.Name).Name + ".dll";
                    foreach (var dir in _probe)
                    {
                        var candidate = Path.Combine(dir, name);
                        if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
                    }
                    return null;
                };
            }

            var path = Path.Combine(bench, "Library", "ScriptAssemblies", "Strada.Core.Editor.dll");
            if (!File.Exists(path))
                FrameworkReferences.Missing($"{path} not found; open or compile the host project first.");
            try
            {
                _editor = Assembly.LoadFrom(path);
                // Touch the type so a load failure surfaces here, with its reason.
                _ = _editor.GetType("Strada.Core.Editor.Templates.StradaTemplates", throwOnError: true);
            }
            catch (Exception e)
            {
                FrameworkReferences.Missing($"Strada.Core.Editor.dll could not be loaded outside Unity: {e.GetType().Name}: {e.Message}");
            }
            return _editor;
        }

        /// <summary>Renders StradaTemplates.GenerateTemplate(templateType, className, ns).</summary>
        public static string GenerateTemplate(string templateType, string className, string ns)
        {
            var asm = Load();
            var templates = asm.GetType("Strada.Core.Editor.Templates.StradaTemplates", throwOnError: true);
            var enumType = asm.GetType("Strada.Core.Editor.Templates.TemplateContextDetector+TemplateType", throwOnError: true);
            var value = Enum.Parse(enumType, templateType);
            var method = templates.GetMethod("GenerateTemplate", BindingFlags.Public | BindingFlags.Static);
            return (string)method.Invoke(null, new[] { value, className, ns });
        }
    }
}
