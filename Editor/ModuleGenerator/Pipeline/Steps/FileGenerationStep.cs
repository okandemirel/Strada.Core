using System;
using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using Strada.Core.Editor.ModuleGenerator.Config;
using Strada.Core.Editor.ModuleGenerator.Models;
using Strada.Core.Editor.ModuleGenerator.Templates;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.ModuleGenerator.Pipeline.Steps
{
    /// <summary>
    /// Writes the module's code files. The source text itself comes from
    /// <see cref="ModuleSourceTemplates"/>, which has no Unity dependency and is compiled
    /// against the real framework for every supported selection in the Unity-free tests;
    /// this step only decides where the files go and writes them.
    /// </summary>
    public class FileGenerationStep : IGenerationStep
    {
        public string Name => "File Generation";
        public int Order => 30;

        private StradaGeneratorSettings _settings;

        public bool CanExecute(GenerationContext context)
        {
            return true;
        }

        private static readonly Regex ValidNamespaceRegex = new Regex(@"^[A-Za-z_][\w]*(\.[A-Za-z_][\w]*)*$", RegexOptions.Compiled);

        public StepResult Execute(GenerationContext context)
        {
            _settings = StradaGeneratorSettings.GetOrCreateSettings();

            var basePath = context.Definition.FullPath;
            var name = context.Definition.ModuleName;
            var ns = context.Definition.FullNamespace;

            if (!ValidNamespaceRegex.IsMatch(ns))
                return StepResult.Error($"Invalid namespace '{ns}': must contain only valid C# identifier characters");

            var options = ToOptions(context.Definition.Components, context.Definition.ModuleType, _settings);
            var files = ModuleSourceTemplates.Files(name, ns, options);

            // The project's config decides the folder of each component; the template only
            // knows the default. The same config drove the folder step, so a file always
            // lands in a folder that step created.
            var config = DirectoryStructureConfig.GetOrCreateConfig();
            if (config.PendingMigration != null)
                return StepResult.Error("The directory layout config needs a migration decision before modules can be generated (Strada ▸ Module Generator ▸ Migrate Directory Config).");
            foreach (var file in files)
                CreateFile($"{basePath}/{config.FolderFor(file.Component)}/{file.FileName}", file.Source, context);

            AssetDatabase.Refresh();

            return StepResult.Ok($"Created {files.Count} files");
        }

        /// <summary>
        /// Maps the generator's selection onto the template options. This is the one place
        /// where "what the user ticked" becomes "what the files may refer to": the module
        /// config is only generated for a Main module, and every other flag passes through.
        /// </summary>
        internal static ModuleTemplateOptions ToOptions(ComponentSelection c, ModuleType moduleType, StradaGeneratorSettings settings)
        {
            return new ModuleTemplateOptions(
                moduleConfig: c.ModuleConfig && moduleType == ModuleType.Main,
                serviceInterface: c.ServiceInterface,
                service: c.Service,
                controller: c.Controller,
                model: c.Model,
                view: c.View,
                ecsSystem: c.EcsSystem,
                ecsComponent: c.EcsComponent,
                entityMediator: c.EntityMediator,
                configData: c.ConfigData,
                valueObject: c.ValueObject,
                events: c.Events,
                signals: c.Signals,
                runtimeTests: c.RuntimeTests,
                editorTests: c.EditorTests,
                summaries: settings == null || settings.GenerateSummaries);
        }

        private void CreateFile(string path, string content, GenerationContext context)
        {
            // The generator's own containment check: a raw StartsWith(Application.dataPath)
            // compared backslashes with forward slashes on Windows and refused every file,
            // and let a sibling such as "AssetsEvil" through everywhere else (M06-01).
            var fullPath = Path.GetFullPath(path);
            if (!StradaModuleGenerator.IsInsideAssetsFolder(fullPath))
                throw new InvalidOperationException($"Path outside project: {fullPath}");

            var dir = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.WriteAllText(fullPath, content);
            context.AddCreatedFile(fullPath);
        }

        public void Rollback(GenerationContext context)
        {
            foreach (var file in context.CreatedFiles)
            {
                if (file.EndsWith(".cs") && File.Exists(file))
                {
                    File.Delete(file);
                }
            }

            AssetDatabase.Refresh();
        }

        /// <summary>
        /// Renders the file that generation would actually write, for the preview panel.
        /// </summary>
        /// <remarks>
        /// The preview used to keep its own copy of these templates, which had already drifted
        /// from what generation emits. Routing the preview through the same templates, with
        /// the same selection, is the only way the two cannot disagree.
        ///
        /// Dispatch is on exact file names built from <paramref name="moduleName"/> rather than
        /// on suffix tests, because suffix tests are ambiguous: a module called "Inventory"
        /// produces "InventoryService.cs", which a StartsWith("I") test mistakes for the
        /// interface file.
        /// </remarks>
        internal static string GeneratePreview(string fileName, string moduleName, string ns,
            StradaGeneratorSettings settings, ComponentSelection components)
        {
            settings ??= StradaGeneratorSettings.GetOrCreateSettings();
            // A caller that does not know the selection gets the generator's common case.
            var selection = components ?? new ComponentSelection();
            var o = ToOptions(selection, ModuleType.Main, settings);

            if (fileName == $"{moduleName}ModuleConfig.cs") return ModuleSourceTemplates.ModuleConfig(moduleName, ns, o);
            if (fileName == $"I{moduleName}Service.cs") return ModuleSourceTemplates.ServiceInterface(moduleName, ns, o);
            if (fileName == $"{moduleName}Service.cs") return ModuleSourceTemplates.Service(moduleName, ns, o);
            if (fileName == $"{moduleName}Controller.cs") return ModuleSourceTemplates.Controller(moduleName, ns, o);
            if (fileName == $"{moduleName}Model.cs") return ModuleSourceTemplates.Model(moduleName, ns, o);
            if (fileName == $"{moduleName}View.cs") return ModuleSourceTemplates.View(moduleName, ns, o);
            if (fileName == $"{moduleName}System.cs") return ModuleSourceTemplates.System(moduleName, ns, o);
            if (fileName == $"{moduleName}Component.cs") return ModuleSourceTemplates.Component(moduleName, ns, o);
            if (fileName == $"{moduleName}Mediator.cs") return ModuleSourceTemplates.Mediator(moduleName, ns, o);
            if (fileName == $"CD_{moduleName}.cs") return ModuleSourceTemplates.ConfigData(moduleName, ns, o);
            if (fileName == $"{moduleName}Config.cs") return ModuleSourceTemplates.ValueObject(moduleName, ns, o);
            if (fileName == $"{moduleName}Events.cs") return ModuleSourceTemplates.Events(moduleName, ns, o);
            if (fileName == $"{moduleName}Signals.cs") return ModuleSourceTemplates.Signals(moduleName, ns, o);
            if (fileName == $"{moduleName}EditorTests.cs") return ModuleSourceTemplates.EditorTests(moduleName, ns);
            if (fileName == $"{moduleName}Tests.cs") return ModuleSourceTemplates.RuntimeTests(moduleName, ns);

            return $"// Preview not available for {fileName}";
        }
    }
}
