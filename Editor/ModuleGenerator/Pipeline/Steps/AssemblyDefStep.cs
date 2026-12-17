using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Strada.Core.Editor.ModuleGenerator.Config;
using Strada.Core.Editor.ModuleGenerator.Models;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.ModuleGenerator.Pipeline.Steps
{
    /// <summary>
    /// Creates assembly definition files.
    /// </summary>
    public class AssemblyDefStep : IGenerationStep
    {
        public string Name => "Assembly Definition";
        public int Order => 20;

        /// <summary>
        /// A module's own assembly (and its editor assembly) exist only for a Main module. Test
        /// assemblies are needed by ANY module that generates test files: without one, a Sub
        /// or Screen module's Tests/Runtime folder compiled into the enclosing runtime
        /// assembly, which has no NUnit reference, and the generated module broke the build.
        /// </summary>
        public bool CanExecute(GenerationContext context)
        {
            var c = context.Definition.Components;
            return (c.AssemblyDefinition && context.Definition.ModuleType == ModuleType.Main)
                   || c.RuntimeTests || c.EditorTests;
        }

        public StepResult Execute(GenerationContext context)
        {
            // Assembly definitions go where the layout puts the code they cover (the editor
            // and test folders), not to fixed paths the config may have renamed.
            var layout = DirectoryStructureConfig.GetOrCreateConfig();
            var basePath = context.Definition.FullPath;
            var name = context.Definition.ModuleName;
            var ns = context.Definition.FullNamespace;

            // Same check FileGenerationStep makes, but this step runs first (Order 20 vs 30), so
            // without its own the namespace reaches the .asmdef before anything validates it.
            // Keywords are refused too: `Game.class` is not a namespace (M06-36).
            if (!CodeGen.CSharpIdentifier.IsValidNamespace(ns, out var badSegment))
                return StepResult.Error($"Invalid namespace '{ns}': '{badSegment}' is not a C# identifier");

            // The assembly the module's runtime code compiles into, which its tests reference:
            // its own for a Main module, the parent's for a module nested inside one.
            string ownAssembly = null;
            var isMainWithAssembly = context.Definition.Components.AssemblyDefinition &&
                                     context.Definition.ModuleType == ModuleType.Main;
            if (isMainWithAssembly)
            {
                var references = new List<string> { "Strada.Core" };

                foreach (var dep in context.Definition.Dependencies)
                {
                    var depAssembly = ModuleDiscovery.FindAssemblyForModule(dep);
                    if (!string.IsNullOrEmpty(depAssembly) && !references.Contains(depAssembly))
                    {
                        references.Add(depAssembly);
                    }
                }

                WriteAsmdef($"{basePath}/{name}.asmdef", ns, ns, references, context,
                    autoReferenced: true, overrideReferences: false);
                context.AssemblyDefPath = $"{basePath}/{name}.asmdef";
                ownAssembly = ns;

                if (context.Definition.Components.EditorScripts)
                {
                    WriteAsmdef($"{basePath}/{layout.FolderFor(ComponentType.EditorScripts)}/{name}.Editor.asmdef",
                        $"{ns}.Editor", $"{ns}.Editor",
                        new List<string> { ns, "Strada.Core", "Strada.Core.Editor" }, context,
                        includePlatforms: new[] { "Editor" }, autoReferenced: true, overrideReferences: false);
                }
            }
            else
            {
                // A nested module's runtime code compiles into whichever .asmdef encloses its
                // folder — which is what its tests must reference. Looked up from the folder,
                // not from a ModuleConfig type: a Sub or Screen parent has no config, and the
                // module-name lookup came back empty for it.
                ownAssembly = FindEnclosingAssemblyName(basePath)
                              ?? (string.IsNullOrEmpty(context.Definition.ParentModuleName)
                                  ? null
                                  : ModuleDiscovery.FindAssemblyForModule(context.Definition.ParentModuleName));
            }

            var testReferences = new List<string>();
            if (ownAssembly != null) testReferences.Add(ownAssembly);
            testReferences.AddRange(new[] { "Strada.Core", "UnityEngine.TestRunner", "UnityEditor.TestRunner" });

            // One assembly per test mode, matching the folders DirectoryStructureConfig
            // declares (Tests/Runtime -> RuntimeTests, Tests/Editor -> EditorTests).
            //
            // Both modes previously shared a single Tests/{name}.Tests.asmdef pinned to
            // includePlatforms: ["Editor"]. Checking "Runtime Tests" therefore produced a
            // Tests/Runtime folder whose code compiled into an editor-only assembly, so
            // play-mode tests could never run on a device — which is the one thing a
            // runtime test exists to do. The editor-only constraint belongs on the editor
            // assembly alone.
            if (context.Definition.Components.RuntimeTests)
            {
                WriteAsmdef($"{basePath}/{layout.FolderFor(ComponentType.RuntimeTests)}/{name}.Tests.asmdef",
                    $"{ns}.Tests", $"{ns}.Tests",
                    new List<string>(testReferences), context,
                    autoReferenced: false, overrideReferences: true,
                    precompiledReferences: new[] { "nunit.framework.dll" },
                    defineConstraints: new[] { "UNITY_INCLUDE_TESTS" });
            }

            if (context.Definition.Components.EditorTests)
            {
                // Unique assembly name, but the rootNamespace stays {ns}.Tests because
                // that is the namespace GenerateEditorTests actually emits; a rootNamespace
                // that disagrees with the code only misleads whoever adds the next file.
                WriteAsmdef($"{basePath}/{layout.FolderFor(ComponentType.EditorTests)}/{name}.Editor.Tests.asmdef",
                    $"{ns}.Editor.Tests", $"{ns}.Tests",
                    new List<string>(testReferences), context,
                    includePlatforms: new[] { "Editor" }, autoReferenced: false, overrideReferences: true,
                    precompiledReferences: new[] { "nunit.framework.dll" },
                    defineConstraints: new[] { "UNITY_INCLUDE_TESTS" });
            }

            context.RequiresRecompilation = true;

            return StepResult.Ok($"Created assembly definitions");
        }

        public void Rollback(GenerationContext context)
        {
            foreach (var file in context.CreatedFiles)
            {
                if (file.EndsWith(".asmdef") && File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            AssetDatabase.Refresh();
        }

        /// <summary>The fields of an .asmdef the editor tools read back.</summary>
        [Serializable]
        private sealed class AsmdefName
        {
            public string name;
            public string rootNamespace;
        }

        /// <summary>
        /// The name of the nearest .asmdef above <paramref name="modulePath"/> (exclusive), or
        /// null when none exists before the Assets folder — in which case the code compiles
        /// into Assembly-CSharp, which a test assembly cannot reference by name.
        /// </summary>
        internal static string FindEnclosingAssemblyName(string modulePath)
        {
            string dir;
            try { dir = Path.GetDirectoryName(Path.GetFullPath(modulePath)); }
            catch (Exception) { return null; }

            return TryReadEnclosingAsmdef(dir, out var name, out _) ? name : null;
        }

        /// <summary>
        /// Reads the nearest .asmdef in <paramref name="folder"/> or above it, up to the Assets
        /// folder: its assembly name and its rootNamespace (empty when it declares none).
        /// </summary>
        internal static bool TryReadEnclosingAsmdef(string folder, out string name, out string rootNamespace)
        {
            name = null;
            rootNamespace = null;

            string assetsRoot;
            string dir;
            try
            {
                assetsRoot = Path.GetFullPath(Application.dataPath);
                dir = Path.GetFullPath(folder);
            }
            catch (Exception)
            {
                return false;
            }

            while (!string.IsNullOrEmpty(dir) && dir.StartsWith(assetsRoot, StringComparison.Ordinal))
            {
                if (Directory.Exists(dir))
                {
                    foreach (var asmdef in Directory.GetFiles(dir, "*.asmdef"))
                    {
                        // The root fields, parsed as JSON: a regex took the first "name"
                        // anywhere in the file, which a versionDefines entry can supply first.
                        AsmdefName parsed;
                        try { parsed = JsonUtility.FromJson<AsmdefName>(File.ReadAllText(asmdef)); }
                        catch (Exception) { continue; }
                        if (string.IsNullOrEmpty(parsed?.name)) continue;

                        name = parsed.name;
                        rootNamespace = parsed.rootNamespace ?? string.Empty;
                        return true;
                    }
                }
                if (string.Equals(dir, assetsRoot, StringComparison.Ordinal)) break;
                dir = Path.GetDirectoryName(dir);
            }
            return false;
        }

        // FRAMEWORK DESIGN: The generated .asmdef sets "allowUnsafeCode": true.
        // Strada's ECS subsystem (SparseSet, EntityCommandBuffer, ParallelComponentJob)
        // uses unsafe pointer access for Burst-compatible hot paths. Modules created from
        // this generator are expected to interoperate with that ECS, so they share the
        // same unsafe-code requirement. Modules that don't need unsafe code can edit
        // the generated .asmdef to flip the flag back to false; the default favours the
        // common case.
        private void WriteAsmdef(string path, string asmName, string rootNamespace,
            List<string> references, GenerationContext context,
            string[] includePlatforms = null,
            bool autoReferenced = true,
            bool overrideReferences = false,
            string[] precompiledReferences = null,
            string[] defineConstraints = null)
        {
            var refsJson = string.Join(",\n        ", references.Select(r => $"\"{EscapeJson(r)}\""));
            var platformsJson = FormatJsonArray(includePlatforms);
            var precompiledJson = FormatJsonArray(precompiledReferences);
            var constraintsJson = FormatJsonArray(defineConstraints);

            var content = $@"{{
    ""name"": ""{EscapeJson(asmName)}"",
    ""rootNamespace"": ""{EscapeJson(rootNamespace)}"",
    ""references"": [
        {refsJson}
    ],
    ""includePlatforms"": [{platformsJson}],
    ""excludePlatforms"": [],
    ""allowUnsafeCode"": true,
    ""overrideReferences"": {overrideReferences.ToString().ToLower()},
    ""precompiledReferences"": [{precompiledJson}],
    ""autoReferenced"": {autoReferenced.ToString().ToLower()},
    ""defineConstraints"": [{constraintsJson}],
    ""versionDefines"": [],
    ""noEngineReferences"": false
}}";

            // This step runs before FileGenerationStep, so its containment guard has not run yet
            // and an unvalidated TargetPath would otherwise write an .asmdef anywhere on disk.
            var fullPath = Path.GetFullPath(path);
            if (!IsInsideAssetsFolder(fullPath))
                throw new InvalidOperationException($"Path outside project: {fullPath}");

            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(fullPath, content);
            context.AddCreatedFile(fullPath);
        }

        // One containment check for the whole generator (M06-01).
        private static bool IsInsideAssetsFolder(string fullPath) => StradaModuleGenerator.IsInsideAssetsFolder(fullPath);

        // Quote, backslash and control characters, so a name cannot break out of its string
        // and inject sibling keys into the .asmdef. Shared with the headless builders.
        private static string EscapeJson(string value) => CodeGen.JsonText.Escape(value);

        private static string FormatJsonArray(string[] items)
        {
            if (items == null || items.Length == 0) return "";
            return "\n        " + string.Join(",\n        ", items.Select(i => $"\"{EscapeJson(i)}\"")) + "\n    ";
        }
    }
}
