using System;
using System.Collections.Generic;

namespace Strada.Core.Editor.ModuleGenerator.Config
{
    /// <summary>Which numbering a set of stored component values was written under.</summary>
    public enum LayoutNumbering
    {
        /// <summary>Before d14df0e (15 Aug 2026): Model = 6 … EditorScripts = 17.</summary>
        Legacy,
        /// <summary>d14df0e and later: Commands = 6, Model = 7 … EditorScripts = 18.</summary>
        Schema1,
    }

    public enum MigrationKind
    {
        /// <summary>Already schema 2; nothing to do (a missing stamp is written).</summary>
        UpToDate,
        /// <summary>A known layout was recognised and converted.</summary>
        Migrated,
        /// <summary>Not a known layout: nothing is changed until someone says which numbering it uses.</summary>
        Ambiguous,
    }

    public sealed class MigrationResult
    {
        public MigrationKind Kind;
        /// <summary>The entries to store. For Ambiguous, a copy of the input, untouched.</summary>
        public List<FolderEntry> Entries = new List<FolderEntry>();
        public List<string> Notes = new List<string>();
        /// <summary>The numbering the stored values were recognised as, when they were.</summary>
        public LayoutNumbering? Recognised;
    }

    /// <summary>
    /// Brings a DirectoryStructureConfig's stored entries to the current numbering. Only an
    /// exact match with a layout this package has ever written as its default is treated
    /// as evidence of the numbering; a path name alone is not — a project that renamed
    /// Scripts/Models to Scripts/Domain, or added a folder, could have done so under either
    /// numbering, and guessing wrong would silently turn its Models folder into a Commands
    /// one. Those assets are reported as ambiguous and left alone (CFG-02).
    /// </summary>
    public static class DirectoryLayoutMigration
    {
        private static FolderEntry E(string path, int component = 0, bool mandatory = false, bool optional = false) =>
            new FolderEntry { Path = path, RequiredComponent = (ComponentType)component, IsMandatory = mandatory, IsOptional = optional };

        // Legacy numbering: ServiceInterface 3, Service 4, Controller 5, Model 6, View 7, EcsSystem 8,
        // EcsComponent 9, EntityMediator 10, ConfigData 11, ValueObject 12, Events 13, Signals 14,
        // RuntimeTests 15, EditorTests 16, EditorScripts 17.
        /// <summary>The default list as written before d14df0e (bc24697), with its own numbering.</summary>
        public static List<FolderEntry> LegacyDefault() => new List<FolderEntry>
        {
            E("Scripts", mandatory: true),
            E("Scripts/Interfaces", 3), E("Scripts/Services", 4), E("Scripts/Controllers", 5),
            E("Scripts/Models", 6), E("Scripts/Views", 7), E("Scripts/Systems", 8), E("Scripts/Components", 9),
            E("Scripts/Events", 13), E("Scripts/Signals", 14),
            E("Scripts/Data/UnityObjects", 11), E("Scripts/Data/ValueObjects", 12),
            E("Editor", 17),
            E("Resources/Configs", optional: true), E("Resources/Prefabs", optional: true),
            E("Tests/Runtime", 15), E("Tests/Editor", 16),
            E("Scenes", optional: true),
        };

        /// <summary>The default list written by d14df0e (Commands added), schema-1 numbering.</summary>
        public static List<FolderEntry> Schema1DefaultA() => new List<FolderEntry>
        {
            E("Scripts", mandatory: true),
            E("Scripts/Interfaces", 3), E("Scripts/Services", 4), E("Scripts/Controllers", 5), E("Scripts/Commands", 6),
            E("Scripts/Models", 7), E("Scripts/Views", 8), E("Scripts/Systems", 9), E("Scripts/Components", 10),
            E("Scripts/Events", 14), E("Scripts/Signals", 15),
            E("Scripts/Data/UnityObjects", 12), E("Scripts/Data/ValueObjects", 13),
            E("Editor", 18),
            E("Resources/Configs", optional: true), E("Resources/Prefabs", optional: true),
            E("Tests/Runtime", 16), E("Tests/Editor", 17),
            E("Scenes", optional: true),
        };

        /// <summary>The default list written by 29e08c9 (authored-asset folders), schema-1 numbering.</summary>
        public static List<FolderEntry> Schema1DefaultB() => new List<FolderEntry>
        {
            E("Scripts", mandatory: true),
            E("Scripts/Interfaces", 3), E("Scripts/Services", 4), E("Scripts/Controllers", 5), E("Scripts/Commands", 6),
            E("Scripts/Models", 7), E("Scripts/Views", 8), E("Scripts/Systems", 9), E("Scripts/Components", 10),
            E("Scripts/Events", 14), E("Scripts/Signals", 15),
            E("Scripts/Data/UnityObjects", 12), E("Scripts/Data/ValueObjects", 13),
            E("Scripts/Editor", 18),
            E("Tests/Runtime", 16), E("Tests/Editor", 17),
            E("Art/Models", optional: true), E("Art/Textures", optional: true), E("Art/Materials", optional: true), E("Art/Prefabs", optional: true),
            E("Prefabs", optional: true), E("Resources", optional: true), E("Scriptables", optional: true), E("Settings", optional: true),
            E("Sprites", optional: true), E("Audio", optional: true), E("Scenes", optional: true),
        };

        /// <summary>Decides what to do with <paramref name="stored"/>, written under <paramref name="schemaVersion"/>.</summary>
        public static MigrationResult Classify(IReadOnlyList<FolderEntry> stored, int schemaVersion)
        {
            stored ??= Array.Empty<FolderEntry>();
            if (schemaVersion >= ModuleLayout.SchemaVersion)
                return Untouched(stored, MigrationKind.UpToDate);

            if (schemaVersion == 1)
            {
                // Stamped by a build that knew the schema-1 numbering: the values are certain.
                var r = Convert(stored, LayoutNumbering.Schema1);
                r.Notes.Insert(0, "Stored under layout schema 1; converted to schema 2.");
                return r;
            }

            // Unversioned. Only an exact match with a default this package has written is
            // proof of the numbering.
            if (Matches(stored, ModuleLayout.DefaultEntries()))
            {
                var r = Untouched(stored, MigrationKind.UpToDate);
                r.Notes.Add("Entries are the current default; stamped as schema 2.");
                return r;
            }
            if (Matches(stored, LegacyDefault()))
            {
                var r = Convert(stored, LayoutNumbering.Legacy);
                r.Notes.Insert(0, "Recognised as the pre-August-2026 default list (legacy numbering): values renumbered.");
                return r;
            }
            if (Matches(stored, Schema1DefaultA()) || Matches(stored, Schema1DefaultB()))
            {
                var r = Convert(stored, LayoutNumbering.Schema1);
                r.Notes.Insert(0, "Recognised as a schema-1 default list: values kept, stamped.");
                return r;
            }

            var ambiguous = Untouched(stored, MigrationKind.Ambiguous);
            ambiguous.Notes.Add("Not a layout this package has written as a default (custom path, or an entry added or removed). " +
                                "The stored values could be legacy or schema-1 numbering; nothing was changed. " +
                                "Open Strada ▸ Module Generator ▸ Migrate Directory Config to choose.");
            return ambiguous;
        }

        /// <summary>
        /// Converts entries whose values are known to use <paramref name="numbering"/> to
        /// schema 2. Legacy values ≥ 6 shift up by one; the reserved Commands value and the
        /// Signals folder entry are dropped (signals share the Events folder).
        /// </summary>
        public static MigrationResult Convert(IReadOnlyList<FolderEntry> stored, LayoutNumbering numbering)
        {
            var result = new MigrationResult { Kind = MigrationKind.Migrated, Recognised = numbering };
            foreach (var e in stored)
            {
                var copy = e.Clone();
                int value = (int)e.RequiredComponent;
                if (numbering == LayoutNumbering.Legacy && value >= ModuleLayout.ReservedCommandsValue)
                {
                    value += 1;
                    result.Notes.Add($"{e.Path}: {value - 1} → {value} ({(ComponentType)value})");
                }
                if (value == ModuleLayout.ReservedCommandsValue)
                {
                    result.Notes.Add($"{e.Path}: dropped (Commands is no longer a module component; a module has Controllers)");
                    continue;
                }
                if (value == (int)ComponentType.Signals)
                {
                    result.Notes.Add($"{e.Path}: dropped (signal files are written to the Events folder)");
                    continue;
                }
                copy.RequiredComponent = (ComponentType)value;
                result.Entries.Add(copy);
            }
            return result;
        }

        /// <summary>The name a stored value would have under <paramref name="numbering"/>, for the migration window.</summary>
        public static string Describe(int value, LayoutNumbering numbering)
        {
            if (value == 0) return "-";
            int schema2 = numbering == LayoutNumbering.Legacy && value >= ModuleLayout.ReservedCommandsValue ? value + 1 : value;
            if (schema2 == ModuleLayout.ReservedCommandsValue) return "Commands (removed)";
            return Enum.IsDefined(typeof(ComponentType), schema2) ? ((ComponentType)schema2).ToString() : $"unknown ({value})";
        }

        /// <summary>Exact match: same count and, per index, the same path, flags and stored value.</summary>
        public static bool Matches(IReadOnlyList<FolderEntry> stored, IReadOnlyList<FolderEntry> known)
        {
            if (stored == null || known == null || stored.Count != known.Count) return false;
            for (int i = 0; i < stored.Count; i++)
            {
                var a = stored[i]; var b = known[i];
                if (a == null || b == null) return false;
                if (!string.Equals(a.Path, b.Path, StringComparison.Ordinal)) return false;
                if (a.IsMandatory != b.IsMandatory || a.IsOptional != b.IsOptional) return false;
                if ((int)a.RequiredComponent != (int)b.RequiredComponent) return false;
            }
            return true;
        }

        private static MigrationResult Untouched(IReadOnlyList<FolderEntry> stored, MigrationKind kind)
        {
            var r = new MigrationResult { Kind = kind };
            foreach (var e in stored) r.Entries.Add(e.Clone());
            return r;
        }
    }
}
