using System;
using System.Collections.Generic;
using Strada.Core.Editor.ModuleGenerator.Models;

namespace Strada.Core.Editor.ModuleGenerator.Config
{
    /// <summary>
    /// What a module is made of. The numbers are the serialized values in every
    /// DirectoryStructureConfig asset; they are explicit so that adding, removing or
    /// reordering a member can never change what an existing asset means (CFG-02).
    /// </summary>
    /// <remarks>
    /// Commands was added between Controller and Model without explicit values (d14df0e,
    /// 15 Aug 2026), which shifted Model..EditorScripts by one in every asset written
    /// before it. It has since been removed — a module has Controllers, not Commands —
    /// and its value stays reserved. Assets written under either numbering are recognised
    /// and converted by <see cref="DirectoryLayoutMigration"/>.
    /// </remarks>
    public enum ComponentType
    {
        None = 0,
        ModuleConfig = 1,
        AssemblyDefinition = 2,
        ServiceInterface = 3,
        Service = 4,
        Controller = 5,
        // 6 is reserved: Commands. Removed in layout schema 2; never reuse the value.
        Model = 7,
        View = 8,
        EcsSystem = 9,
        EcsComponent = 10,
        EntityMediator = 11,
        ConfigData = 12,
        ValueObject = 13,
        Events = 14,
        Signals = 15,
        RuntimeTests = 16,
        EditorTests = 17,
        EditorScripts = 18
    }

    /// <summary>One folder of a module: where it is and what puts it there.</summary>
    [Serializable]
    public class FolderEntry
    {
        public string Path;
        public bool IsMandatory;
        public bool IsOptional;
        public ComponentType RequiredComponent = ComponentType.None;

        public FolderEntry Clone() => new FolderEntry
        {
            Path = Path, IsMandatory = IsMandatory, IsOptional = IsOptional, RequiredComponent = RequiredComponent
        };
    }

    /// <summary>
    /// The single table the generator's folders, files, preview and validator are derived
    /// from. The folder list, the optional-folder list in the folder step, the file paths
    /// in the templates and the tree in the preview used to be four separate copies that
    /// had already drifted: the config wanted Scripts/Signals while the file went to
    /// Scripts/Events, and the Art/Scriptables/Settings entries were never created (CFG-03).
    /// </summary>
    public static class ModuleLayout
    {
        /// <summary>Stamped into a DirectoryStructureConfig once its entries use this table's numbering.</summary>
        public const int SchemaVersion = 2;

        /// <summary>The value Commands had; kept out of <see cref="ComponentType"/> for good.</summary>
        public const int ReservedCommandsValue = 6;

        /// <summary>A fresh copy of the default layout.</summary>
        public static List<FolderEntry> DefaultEntries() => new List<FolderEntry>
        {
            // Code lives under Scripts/ — Editor/ included, since edit-mode code is still
            // code — and authored assets live at the module root, where an artist or
            // designer finds them without walking through Scripts/.
            new FolderEntry { Path = "Scripts", IsMandatory = true },
            new FolderEntry { Path = "Scripts/Interfaces", RequiredComponent = ComponentType.ServiceInterface },
            new FolderEntry { Path = "Scripts/Services", RequiredComponent = ComponentType.Service },
            new FolderEntry { Path = "Scripts/Controllers", RequiredComponent = ComponentType.Controller },
            new FolderEntry { Path = "Scripts/Models", RequiredComponent = ComponentType.Model },
            new FolderEntry { Path = "Scripts/Views", RequiredComponent = ComponentType.View },
            new FolderEntry { Path = "Scripts/Systems", RequiredComponent = ComponentType.EcsSystem },
            new FolderEntry { Path = "Scripts/Components", RequiredComponent = ComponentType.EcsComponent },
            // Events and signals are both messages; they share a folder.
            new FolderEntry { Path = "Scripts/Events", RequiredComponent = ComponentType.Events },
            new FolderEntry { Path = "Scripts/Data/UnityObjects", RequiredComponent = ComponentType.ConfigData },
            new FolderEntry { Path = "Scripts/Data/ValueObjects", RequiredComponent = ComponentType.ValueObject },
            new FolderEntry { Path = "Scripts/Editor", RequiredComponent = ComponentType.EditorScripts },

            // Tests: their own assemblies, so they sit beside Scripts/, not in it.
            new FolderEntry { Path = "Tests/Runtime", RequiredComponent = ComponentType.RuntimeTests },
            new FolderEntry { Path = "Tests/Editor", RequiredComponent = ComponentType.EditorTests },

            // Authored assets. Which of them a module gets is the author's call; the
            // selection flag for each is decided by the first path segment (Art/*, Prefabs…).
            new FolderEntry { Path = "Art/Models", IsOptional = true },
            new FolderEntry { Path = "Art/Textures", IsOptional = true },
            new FolderEntry { Path = "Art/Materials", IsOptional = true },
            new FolderEntry { Path = "Art/Prefabs", IsOptional = true },
            new FolderEntry { Path = "Prefabs", IsOptional = true },
            new FolderEntry { Path = "Resources", IsOptional = true },
            new FolderEntry { Path = "Scriptables", IsOptional = true },
            new FolderEntry { Path = "Settings", IsOptional = true },
            new FolderEntry { Path = "Sprites", IsOptional = true },
            new FolderEntry { Path = "Audio", IsOptional = true },
            new FolderEntry { Path = "Scenes", IsOptional = true },
        };

        /// <summary>
        /// The component whose folder <paramref name="type"/> shares: signals live with
        /// events, a mediator lives with its view, and the module config and assembly
        /// definition sit at the code root. Everything else owns its folder.
        /// </summary>
        public static ComponentType FolderOwner(ComponentType type)
        {
            switch (type)
            {
                case ComponentType.Signals: return ComponentType.Events;
                case ComponentType.EntityMediator: return ComponentType.View;
                case ComponentType.ModuleConfig:
                case ComponentType.AssemblyDefinition:
                    return ComponentType.None;
                default: return type;
            }
        }

        /// <summary>
        /// The folder, relative to the module root, that <paramref name="type"/>'s files go
        /// into — from <paramref name="entries"/> when given (a project's own config), else
        /// from the default table.
        /// </summary>
        public static string FolderFor(ComponentType type, IReadOnlyList<FolderEntry> entries = null)
        {
            var owner = FolderOwner(type);
            var found = Find(entries, owner) ?? Find(DefaultEntries(), owner);
            return found?.Path ?? "Scripts";
        }

        private static FolderEntry Find(IReadOnlyList<FolderEntry> entries, ComponentType owner)
        {
            if (entries == null) return null;
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null) continue;
                if (owner == ComponentType.None ? e.IsMandatory : e.RequiredComponent == owner)
                    return e;
            }
            return null;
        }

        /// <summary>Whether the selection asks for <paramref name="type"/> itself.</summary>
        public static bool IsSelected(ComponentSelection c, ComponentType type)
        {
            switch (type)
            {
                case ComponentType.ModuleConfig: return c.ModuleConfig;
                case ComponentType.AssemblyDefinition: return c.AssemblyDefinition;
                case ComponentType.ServiceInterface: return c.ServiceInterface;
                case ComponentType.Service: return c.Service;
                case ComponentType.Controller: return c.Controller;
                case ComponentType.Model: return c.Model;
                case ComponentType.View: return c.View;
                case ComponentType.EcsSystem: return c.EcsSystem;
                case ComponentType.EcsComponent: return c.EcsComponent;
                case ComponentType.EntityMediator: return c.EntityMediator;
                case ComponentType.ConfigData: return c.ConfigData;
                case ComponentType.ValueObject: return c.ValueObject;
                case ComponentType.Events: return c.Events;
                case ComponentType.Signals: return c.Signals;
                case ComponentType.RuntimeTests: return c.RuntimeTests;
                case ComponentType.EditorTests: return c.EditorTests;
                case ComponentType.EditorScripts: return c.EditorScripts;
                default: return false;
            }
        }

        /// <summary>
        /// Whether the folder owned by <paramref name="owner"/> is needed: it is when the
        /// owner or anything that shares its folder is selected.
        /// </summary>
        public static bool FolderNeeded(ComponentSelection c, ComponentType owner)
        {
            if (owner == ComponentType.None) return false;
            foreach (ComponentType t in Enum.GetValues(typeof(ComponentType)))
            {
                if (FolderOwner(t) == owner && IsSelected(c, t)) return true;
            }
            return false;
        }

        /// <summary>Whether the selection asks for the optional folder at <paramref name="path"/>.</summary>
        public static bool IsOptionalSelected(ComponentSelection c, string path)
        {
            if (string.IsNullOrEmpty(path)) return false;
            int slash = path.IndexOf('/');
            var top = slash < 0 ? path : path.Substring(0, slash);
            switch (top)
            {
                case "Art": return c.FolderArt;
                case "Prefabs": return c.FolderPrefabs;
                case "Resources": return c.FolderResources;
                case "Scenes": return c.FolderScenes;
                case "Sprites": return c.FolderSprites;
                case "Audio": return c.FolderAudio;
                case "Scriptables": return c.FolderScriptables;
                case "Settings": return c.FolderSettings;
                default: return false;
            }
        }

        /// <summary>
        /// Every folder the selection produces, in table order: the mandatory ones, the
        /// folder of each selected component, and the optional folders the author ticked.
        /// </summary>
        public static List<string> FoldersFor(IReadOnlyList<FolderEntry> entries, ComponentSelection c)
        {
            var result = new List<string>();
            entries ??= DefaultEntries();
            for (int i = 0; i < entries.Count; i++)
            {
                var e = entries[i];
                if (e == null || string.IsNullOrEmpty(e.Path)) continue;
                bool wanted = e.IsMandatory
                    || (e.RequiredComponent != ComponentType.None && FolderNeeded(c, e.RequiredComponent))
                    || (e.IsOptional && IsOptionalSelected(c, e.Path));
                if (wanted && !result.Contains(e.Path)) result.Add(e.Path);
            }
            // A project's list may lack an entry for a component it selects (an entry deleted
            // by hand). FolderFor falls back to the default folder for it, so the file will be
            // written there; the folder list must say so too, or the preview and the folder
            // step disagree with the file step.
            foreach (ComponentType t in Enum.GetValues(typeof(ComponentType)))
            {
                if (t == ComponentType.None || !IsSelected(c, t)) continue;
                var folder = FolderFor(t, entries);
                if (!result.Contains(folder)) result.Add(folder);
            }
            return result;
        }
    }
}
