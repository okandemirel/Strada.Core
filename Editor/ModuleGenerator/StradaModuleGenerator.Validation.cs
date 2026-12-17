using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Strada.Core.Editor.ModuleGenerator.Models;
using UnityEngine;

namespace Strada.Core.Editor.ModuleGenerator
{
    public partial class StradaModuleGenerator
    {
        // Names that would shadow a namespace or collide with the generated layout. C# keywords
        // are not listed: they are all lowercase and the name must be PascalCase, so the
        // keyword entries this set used to carry could never match (M10-121). Keywords matter
        // for the namespace, whose segments go through CSharpIdentifier.
        private static readonly HashSet<string> ReservedNames = new HashSet<string>
        {
            "System", "Unity", "UnityEngine", "UnityEditor", "Strada", "Module", "Test", "Editor"
        };

        private static readonly Regex PascalCaseRegex = new Regex(@"^[A-Z][a-zA-Z0-9]*$");

        private bool ValidateAll()
        {
            _validationMessages.Clear();

            ValidateModuleName();
            ValidateNamespace();
            ValidateTargetPath();
            ValidateModuleType();
            ValidateComponents();

            return !_validationMessages.Exists(m => m.Severity == ValidationSeverity.Error);
        }

        private void ValidateModuleName()
        {
            var name = _moduleDefinition.ModuleName;

            if (string.IsNullOrEmpty(name))
            {
                _validationMessages.Add(ValidationMessage.Error("Module name is required.", "ModuleName"));
                return;
            }

            if (name.Length < 2)
            {
                _validationMessages.Add(ValidationMessage.Error("Module name must be at least 2 characters.", "ModuleName"));
                return;
            }

            if (name.Length > 64)
            {
                _validationMessages.Add(ValidationMessage.Error("Module name must be 64 characters or less.", "ModuleName"));
                return;
            }

            if (!char.IsUpper(name[0]))
            {
                _validationMessages.Add(ValidationMessage.Error("Module name must start with an uppercase letter (PascalCase).", "ModuleName"));
                return;
            }

            if (!PascalCaseRegex.IsMatch(name))
            {
                _validationMessages.Add(ValidationMessage.Error("Module name must be PascalCase (letters and numbers only).", "ModuleName"));
                return;
            }

            if (ReservedNames.Contains(name))
            {
                _validationMessages.Add(ValidationMessage.Error($"'{name}' is a reserved name.", "ModuleName"));
                return;
            }

            if (ModuleDiscovery.ModuleExists(name))
            {
                _validationMessages.Add(ValidationMessage.Error($"Module '{name}' already exists.", "ModuleName"));
                return;
            }

            if (name.Length > 40)
            {
                _validationMessages.Add(ValidationMessage.Warning("Consider using a shorter module name.", "ModuleName"));
            }
        }

        private void ValidateNamespace()
        {
            var ns = _moduleDefinition.Namespace;

            if (string.IsNullOrEmpty(ns))
            {
                _validationMessages.Add(ValidationMessage.Error("Namespace is required.", "Namespace"));
                return;
            }

            var parts = ns.Split('.');
            foreach (var part in parts)
            {
                if (string.IsNullOrEmpty(part))
                {
                    _validationMessages.Add(ValidationMessage.Error("Namespace contains empty segments.", "Namespace"));
                    return;
                }

                if (!char.IsLetter(part[0]))
                {
                    _validationMessages.Add(ValidationMessage.Error($"Namespace segment '{part}' must start with a letter.", "Namespace"));
                    return;
                }
            }

            // The checks above passed `Game.class` and `Game.My-Mod`; the generation steps
            // then refused the namespace, or the generated code did not compile (M10-77).
            if (!CodeGen.CSharpIdentifier.IsValidNamespace(ns, out var badSegment))
            {
                _validationMessages.Add(ValidationMessage.Error(
                    CodeGen.CSharpIdentifier.IsKeyword(badSegment)
                        ? $"Namespace segment '{badSegment}' is a C# keyword."
                        : $"Namespace segment '{badSegment}' must contain only letters, digits and underscores.",
                    "Namespace"));
                return;
            }

            if (parts.Length > 6)
            {
                _validationMessages.Add(ValidationMessage.Warning("Very deep namespace hierarchy may cause issues.", "Namespace"));
            }
        }

        private void ValidateTargetPath()
        {
            var path = _moduleDefinition.TargetPath;

            if (string.IsNullOrEmpty(path))
            {
                _validationMessages.Add(ValidationMessage.Error("Target path is required.", "TargetPath"));
                return;
            }

            if (!IsInsideAssetsFolder(path))
            {
                _validationMessages.Add(ValidationMessage.Error("Target path must be within the Assets folder.", "TargetPath"));
                return;
            }

            if (!Directory.Exists(path))
            {
                _validationMessages.Add(ValidationMessage.Warning($"Target path '{path}' does not exist. It will be created.", "TargetPath"));
            }

            var fullPath = _moduleDefinition.FullPath;
            if (!string.IsNullOrEmpty(fullPath) && Directory.Exists(fullPath))
            {
                _validationMessages.Add(ValidationMessage.Error($"Folder '{fullPath}' already exists.", "TargetPath"));
            }
        }

        /// <summary>
        /// Returns true if the (possibly relative) path resolves to a location inside the
        /// project's Assets folder.
        /// </summary>
        /// <remarks>
        /// The path has to be canonicalised first: an uncanonicalised StartsWith("Assets") test
        /// is satisfied by both "Assets/../../anything" and "AssetsEvil/anything", and the
        /// generator hands this path straight to Directory.CreateDirectory and File.WriteAllText.
        /// </remarks>
        internal static bool IsInsideAssetsFolder(string path)
        {
            if (string.IsNullOrEmpty(path))
                return false;

            string fullPath;
            string assetsRoot;
            try
            {
                fullPath = Path.GetFullPath(path);
                assetsRoot = Path.GetFullPath(Application.dataPath);
            }
            catch (Exception)
            {
                // Malformed path (invalid characters, too long) cannot be proven contained.
                return false;
            }

            // Never culture-sensitive, and with a trailing separator; see IsPathInsideRoot.
            return IsPathInsideRoot(fullPath, assetsRoot, Path.DirectorySeparatorChar);
        }

        /// <summary>
        /// True when the absolute <paramref name="fullPath"/> lies inside <paramref name="root"/>
        /// on a file system whose directory separator is <paramref name="separator"/>.
        /// </summary>
        /// <remarks>
        /// On Windows ('\\') both separators are accepted and folded together, because
        /// Path.GetFullPath returns backslashes while Application.dataPath always uses
        /// forward slashes; a raw StartsWith of the two rejected every file (M06-01), and
        /// the comparison ignores case as the file system does. Elsewhere a backslash is an
        /// ordinary file-name character, so nothing is folded and the comparison is exact.
        /// The separator is a parameter so the Windows behaviour is testable on any host.
        /// </remarks>
        internal static bool IsPathInsideRoot(string fullPath, string root, char separator)
        {
            if (string.IsNullOrEmpty(fullPath) || string.IsNullOrEmpty(root))
                return false;

            bool windows = separator == '\\';
            if (windows)
            {
                fullPath = fullPath.Replace('/', '\\');
                root = root.Replace('/', '\\');
            }

            root = root.TrimEnd(separator, '/') + separator;

            // With the trailing separator so "AssetsEvil" cannot prefix-match "Assets".
            return fullPath.StartsWith(root, windows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        private void ValidateModuleType()
        {
            if (_moduleDefinition.ModuleType == ModuleType.Sub)
            {
                if (string.IsNullOrEmpty(_moduleDefinition.ParentModuleName))
                {
                    _validationMessages.Add(ValidationMessage.Error("Sub modules require a parent module.", "ParentModule"));
                }
            }

            // Selecting a parent sets the target path to the parent's folder, but the path
            // stays editable; a module generated elsewhere is not inside its parent (M06-41).
            var parentPath = _moduleDefinition.ParentModulePath;
            if (_moduleDefinition.ModuleType != ModuleType.Main &&
                !string.IsNullOrEmpty(parentPath) &&
                !IsSameOrInside(_moduleDefinition.TargetPath, parentPath))
            {
                _validationMessages.Add(ValidationMessage.Warning(
                    $"Target path is outside the parent module '{_moduleDefinition.ParentModuleName}' ({parentPath}).",
                    "TargetPath"));
            }
        }

        private static bool IsSameOrInside(string path, string root)
        {
            if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(root))
                return false;

            path = path.Replace('\\', '/').TrimEnd('/');
            root = root.Replace('\\', '/').TrimEnd('/');
            return string.Equals(path, root, StringComparison.Ordinal) ||
                   path.StartsWith(root + "/", StringComparison.Ordinal);
        }

        private void ValidateComponents()
        {
            var components = _moduleDefinition.Components;

            // Every selection that writes a file counts (M06-44): the asmdef and the editor
            // scripts' asmdef as well as the HasAny* groups.
            if (!components.ModuleConfig &&
                !components.AssemblyDefinition &&
                !components.EditorScripts &&
                !components.HasAnyMvcs &&
                !components.HasAnyEcs &&
                !components.HasAnyData &&
                !components.HasAnyTests)
            {
                _validationMessages.Add(ValidationMessage.Warning("No components selected to generate.", "Components"));
            }

            if (components.Service && !components.ServiceInterface)
            {
                _validationMessages.Add(ValidationMessage.Info("Service selected without interface. Interface is recommended.", "Components"));
            }

            if (components.ServiceInterface && !components.Service)
            {
                _validationMessages.Add(ValidationMessage.Warning("Service Interface selected without a Service: nothing implements or registers it, and the controller will not receive one.", "Components"));
            }

            // The two selections below produce a file that names a type only the other
            // selection generates: CD_{Name} : ConfigData<{Name}Config> and
            // {Name}Mediator : EntityMediator<{Name}View>. They are errors, not advice — the
            // module would not compile — and errors block generation.
            if (components.ConfigData && !components.ValueObject)
            {
                _validationMessages.Add(ValidationMessage.Error("ConfigData requires ValueObject: CD_{Name} derives from ConfigData<{Name}Config>.", "Components"));
            }

            if (components.EntityMediator && !components.View)
            {
                _validationMessages.Add(ValidationMessage.Error("Entity Mediator requires View: {Name}Mediator derives from EntityMediator<{Name}View>.", "Components"));
            }

            if (components.EntityMediator && !components.EcsComponent)
            {
                _validationMessages.Add(ValidationMessage.Warning("Entity Mediator typically requires a Component.", "Components"));
            }
        }
    }
}
