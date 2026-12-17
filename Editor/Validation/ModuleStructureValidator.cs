using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Validation
{
    /// <summary>
    /// Validates module folder structure and naming conventions.
    /// Requirements: 14.6
    /// </summary>
    public class ModuleStructureValidator
    {
        // The folders a module may have, from the same table the generator creates them
        // from — the project's own layout config when there is one, else the defaults
        // (M06-27). The validator used to require Controllers/Data/Interfaces/Systems of every
        // module — folders the generator only creates for the components an author selects
        // — and to list Commands and Signals folders the generator no longer produces.
        private static IEnumerable<string> KnownScriptFolders()
        {
            foreach (var entry in ModuleGenerator.Config.DirectoryStructureConfig.CurrentEntries())
            {
                if (entry?.Path != null && entry.Path.StartsWith("Scripts/", System.StringComparison.Ordinal))
                    yield return entry.Path.Substring("Scripts/".Length);
            }
        }

        /// <summary>The module folder name without its trailing "Module" (and only that one).</summary>
        private static string BaseName(string moduleName) =>
            moduleName.EndsWith("Module", System.StringComparison.Ordinal)
                ? moduleName.Substring(0, moduleName.Length - "Module".Length)
                : moduleName;

        private static readonly Regex PascalCasePattern = new Regex(@"^[A-Z][a-zA-Z0-9]*$", RegexOptions.Compiled);

        [MenuItem("Strada/Validate Module Structure")]
        public static void ValidateAllModules()
        {
            // Assets/Modules and the generator's configured target path (M06-27).
            var roots = ModuleGenerator.ModuleDiscovery.ModuleRoots();
            var modules = roots
                .Where(Directory.Exists)
                .SelectMany(root => Directory.GetDirectories(root))
                .ToArray();
            if (modules.Length == 0)
            {
                Debug.Log($"[Strada] No modules found in {string.Join(", ", roots)}");
                return;
            }

            var issues = new List<ValidationIssue>();

            foreach (var modulePath in modules)
            {
                issues.AddRange(ValidateModule(modulePath));
            }

            if (issues.Count == 0)
            {
                Debug.Log($"[Strada] All {modules.Length} modules passed validation ✓");
            }
            else
            {
                Debug.LogWarning($"[Strada] Found {issues.Count} issues in module structure:");
                foreach (var issue in issues)
                {
                    switch (issue.Severity)
                    {
                        case ValidationSeverity.Error:
                            Debug.LogError($"  ERROR: {issue.Message}");
                            break;
                        case ValidationSeverity.Warning:
                            Debug.LogWarning($"  WARNING: {issue.Message}");
                            break;
                        default:
                            Debug.Log($"  INFO: {issue.Message}");
                            break;
                    }
                }
            }
        }

        /// <summary>
        /// Validates a single module's structure.
        /// </summary>
        public static IEnumerable<ValidationIssue> ValidateModule(string modulePath)
        {
            var issues = new List<ValidationIssue>();
            var moduleName = Path.GetFileName(modulePath);

            if (!moduleName.EndsWith("Module"))
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    $"Module folder '{moduleName}' should end with 'Module' (e.g., {moduleName}Module)",
                    $"Rename folder to '{moduleName}Module'")
                    .WithFile(modulePath));
            }

            var baseName = BaseName(moduleName);
            if (!string.IsNullOrEmpty(baseName) && !IsPascalCase(baseName))
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Warning,
                    $"Module name '{moduleName}' should follow PascalCase convention",
                    "Use PascalCase for module names (e.g., PlayerModule, InventoryModule)")
                    .WithFile(modulePath));
            }

            var scriptsPath = Path.Combine(modulePath, "Scripts");
            if (!Directory.Exists(scriptsPath))
            {
                issues.Add(new ValidationIssue(
                    ValidationSeverity.Error,
                    $"Module '{moduleName}' is missing required 'Scripts' folder",
                    "Create a 'Scripts' folder inside the module directory")
                    .WithFile(modulePath));
                return issues;
            }

            // A folder under Scripts/ the layout does not know is worth a look, not an error:
            // the generator never made it, so either the author added it on purpose or it
            // is a leftover (Scripts/Commands from an older generator, say). Nested folders
            // are checked too (Scripts/Data/Legacy); below a known leaf folder anything goes.
            var known = new HashSet<string>(KnownScriptFolders());
            ReportUnknownFolders(scriptsPath, "", known, moduleName, issues);

            // The generator writes {Name}.asmdef at the module root; older hand-made modules
            // kept it under Scripts/. Either satisfies the check.
            var assemblyDefPath = Path.Combine(modulePath, $"{baseName}.asmdef");
            if (!File.Exists(assemblyDefPath) && !File.Exists(Path.Combine(scriptsPath, $"{baseName}.asmdef")))
            {
                var altPath = Path.Combine(modulePath, $"{moduleName}.asmdef");
                if (!File.Exists(altPath) && !File.Exists(Path.Combine(scriptsPath, $"{moduleName}.asmdef")))
                {
                    issues.Add(new ValidationIssue(
                        ValidationSeverity.Warning,
                        $"Module '{moduleName}' is missing assembly definition file",
                        $"Create an assembly definition file at: {assemblyDefPath}")
                        .WithFile(scriptsPath));
                }
            }

            issues.AddRange(ValidateFileNaming(scriptsPath, moduleName));

            return issues;
        }

        private static void ReportUnknownFolders(string dirPath, string relativeDir, HashSet<string> known,
            string moduleName, List<ValidationIssue> issues)
        {
            foreach (var dir in Directory.GetDirectories(dirPath))
            {
                var relative = relativeDir.Length == 0 ? Path.GetFileName(dir) : relativeDir + "/" + Path.GetFileName(dir);
                bool isKnown = known.Contains(relative);
                bool isAncestor = known.Any(k => k.StartsWith(relative + "/", System.StringComparison.Ordinal));

                if (!isKnown && !isAncestor)
                {
                    issues.Add(new ValidationIssue(
                        ValidationSeverity.Info,
                        $"Module '{moduleName}' has a folder the module layout does not define: Scripts/{relative}",
                        "Known folders: " + string.Join(", ", known))
                        .WithFile(dir));
                    continue;
                }

                // Only a pure ancestor (Scripts/Data) has layout-defined children to check.
                if (isAncestor && !isKnown)
                    ReportUnknownFolders(dir, relative, known, moduleName, issues);
            }
        }

        /// <summary>
        /// Validates file naming conventions within a module.
        /// </summary>
        private static IEnumerable<ValidationIssue> ValidateFileNaming(string scriptsPath, string moduleName)
        {
            var issues = new List<ValidationIssue>();
            var csFiles = Directory.GetFiles(scriptsPath, "*.cs", SearchOption.AllDirectories);
            var modulePrefix = BaseName(moduleName);

            foreach (var file in csFiles)
            {
                var fileName = Path.GetFileNameWithoutExtension(file);

                if (!IsPascalCase(fileName))
                {
                    issues.Add(new ValidationIssue(
                        ValidationSeverity.Warning,
                        $"File '{fileName}.cs' in '{moduleName}' should follow PascalCase convention",
                        "Rename file to use PascalCase")
                        .WithFile(file));
                }

                if (fileName.Contains("MonoBehaviour") && !fileName.StartsWith(modulePrefix))
                {
                    issues.Add(new ValidationIssue(
                        ValidationSeverity.Info,
                        $"MonoBehaviour '{fileName}' in '{moduleName}' could be prefixed with '{modulePrefix}'",
                        $"Consider renaming to '{modulePrefix}{fileName}'")
                        .WithFile(file));
                }
            }

            return issues;
        }

        /// <summary>
        /// Checks if a string follows PascalCase convention.
        /// </summary>
        public static bool IsPascalCase(string name)
        {
            if (string.IsNullOrEmpty(name))
                return false;

            if (!char.IsUpper(name[0]))
                return false;

            if (name.Contains("__") || name.StartsWith("_") || name.EndsWith("_"))
                return false;

            return PascalCasePattern.IsMatch(name.Replace("_", ""));
        }

    }
}
