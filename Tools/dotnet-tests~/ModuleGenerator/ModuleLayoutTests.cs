using System;
using System.Linq;
using NUnit.Framework;
using Strada.Core.Editor.ModuleGenerator.Config;
using Strada.Core.Editor.ModuleGenerator.Models;
using Strada.Core.Editor.ModuleGenerator.Templates;

namespace Strada.Core.DotnetTests.ModuleGenerator
{
    /// <summary>
    /// CFG-01/03: one table decides folders, files and selection. These pin the contract
    /// the generator, the preview and the validator all read from.
    /// </summary>
    [TestFixture]
    public class ModuleLayoutTests
    {
        [Test]
        public void ComponentValues_AreExplicitAndCommandsStaysReserved()
        {
            Assert.That((int)ComponentType.Controller, Is.EqualTo(5));
            Assert.That((int)ComponentType.Model, Is.EqualTo(7), "Model keeps the value it had once Commands shifted it");
            Assert.That((int)ComponentType.EditorScripts, Is.EqualTo(18));
            Assert.That(Enum.IsDefined(typeof(ComponentType), ModuleLayout.ReservedCommandsValue), Is.False, "6 must never be reused");
            Assert.That(Enum.GetNames(typeof(ComponentType)), Does.Not.Contain("Commands"));
        }

        [Test]
        public void EveryComponentHasAFolder_AndSharedOnesShare()
        {
            foreach (ComponentType t in Enum.GetValues(typeof(ComponentType)))
            {
                if (t == ComponentType.None) continue;
                Assert.That(ModuleLayout.FolderFor(t), Is.Not.Empty, t.ToString());
            }
            Assert.That(ModuleLayout.FolderFor(ComponentType.Signals), Is.EqualTo(ModuleLayout.FolderFor(ComponentType.Events)), "signals live with events (CFG-03)");
            Assert.That(ModuleLayout.FolderFor(ComponentType.EntityMediator), Is.EqualTo(ModuleLayout.FolderFor(ComponentType.View)));
            Assert.That(ModuleLayout.FolderFor(ComponentType.ModuleConfig), Is.EqualTo("Scripts"));
            Assert.That(ModuleLayout.FolderFor(ComponentType.Controller), Is.EqualTo("Scripts/Controllers"));
            Assert.That(ModuleLayout.DefaultEntries().Select(e => e.Path), Does.Not.Contain("Scripts/Commands").And.Not.Contain("Scripts/Signals"));
        }

        [Test]
        public void FoldersFor_FollowsTheSelection()
        {
            var c = new ComponentSelection { Signals = true, Events = false, Controller = true, Service = false, ServiceInterface = false, ConfigData = false, ValueObject = false, FolderPrefabs = false, FolderResources = false, FolderArt = true };
            var folders = ModuleLayout.FoldersFor(null, c);

            Assert.That(folders, Does.Contain("Scripts"), "mandatory");
            Assert.That(folders, Does.Contain("Scripts/Controllers"));
            Assert.That(folders, Does.Contain("Scripts/Events"), "a Signals-only selection still needs the shared folder");
            Assert.That(folders, Does.Not.Contain("Scripts/Services"));
            Assert.That(folders, Is.SupersetOf(new[] { "Art/Models", "Art/Textures", "Art/Materials", "Art/Prefabs" }), "Art selects every Art/* entry");
            Assert.That(folders, Does.Not.Contain("Prefabs").And.Not.Contain("Resources"));
        }

        [Test]
        public void ScriptablesAndSettings_AreSelectable()
        {
            var c = new ComponentSelection { FolderScriptables = true, FolderSettings = true };
            var folders = ModuleLayout.FoldersFor(null, c);
            Assert.That(folders, Does.Contain("Scriptables").And.Contain("Settings"));
        }

        [Test]
        public void GeneratedFiles_LandInTheirComponentsFolder()
        {
            var o = new ModuleTemplateOptions(moduleConfig: true, controller: true, events: true, signals: true, view: true, entityMediator: true, ecsComponent: true);
            var files = ModuleSourceTemplates.Files("Inventory", "Game.Inventory", o);

            foreach (var f in files)
                Assert.That(f.RelativePath, Is.EqualTo(ModuleLayout.FolderFor(f.Component) + "/" + f.FileName), f.FileName);
            Assert.That(files.Single(f => f.FileName == "InventorySignals.cs").RelativePath, Is.EqualTo("Scripts/Events/InventorySignals.cs"));
            Assert.That(files.Single(f => f.FileName == "InventoryMediator.cs").RelativePath, Is.EqualTo("Scripts/Views/InventoryMediator.cs"));
        }

        [Test]
        public void EveryGeneratedFile_HasAFolderTheSelectionCreates()
        {
            // The folder step and the file step read the same table: a file must never be
            // written into a folder the selection did not create.
            var c = new ComponentSelection { Model = true, View = true, EcsSystem = true, EcsComponent = true, EntityMediator = true, Events = true, Signals = true, RuntimeTests = true, EditorTests = true, EditorScripts = true };
            var folders = ModuleLayout.FoldersFor(null, c);
            var o = new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true, controller: true, model: true, view: true, ecsSystem: true, ecsComponent: true, entityMediator: true, configData: true, valueObject: true, events: true, signals: true, runtimeTests: true, editorTests: true);
            foreach (var f in ModuleSourceTemplates.Files("Inventory", "Game.Inventory", o))
                Assert.That(folders, Does.Contain(ModuleLayout.FolderFor(f.Component)), f.FileName);
        }

        [Test]
        public void AProjectsOwnEntries_OverrideTheFolder()
        {
            var entries = ModuleLayout.DefaultEntries();
            entries.Single(e => e.RequiredComponent == ComponentType.Model).Path = "Scripts/Domain";

            Assert.That(ModuleLayout.FolderFor(ComponentType.Model, entries), Is.EqualTo("Scripts/Domain"));
            Assert.That(ModuleLayout.FoldersFor(entries, new ComponentSelection { Model = true }), Does.Contain("Scripts/Domain"));
        }
    }
}
