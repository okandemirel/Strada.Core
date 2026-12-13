using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Strada.Core.DI.AutoBinding;
using UnityEngine;

namespace Strada.Core.DI
{
    public static class ContainerBuilderExtensions
    {
        public static IContainerBuilder RegisterAutoBindings(this IContainerBuilder builder)
        {
            return RegisterAutoBindings(builder, null, null, false);
        }

        public static IContainerBuilder RegisterAutoBindings(
            this IContainerBuilder builder,
            IReadOnlyList<string> includePatterns,
            IReadOnlyList<string> excludePatterns,
            bool forceRuntime = false)
        {
            if (forceRuntime)
            {
                RuntimeAutoBindingScanner.RegisterAll(builder, includePatterns, excludePatterns);
                return builder;
            }

            // An assembly whose generated registry lists every attributed type in it is served by
            // that list; every other matching assembly is scanned by reflection. The entries of
            // both are then registered as ONE set, in the scanner's global priority and type-name
            // order, with the scanner's own attribute rules, so this registers exactly what a scan
            // of every assembly would. It used to probe Assembly-CSharp(-firstpass) alone: an
            // asmdef's registry was never used, and once an Assembly-CSharp registry existed every
            // other assembly was skipped and the patterns were ignored (M01-09 / M08-01).
            var entries = new List<AutoBindingEntry>();
            var scanExcludes = new List<string>(excludePatterns ?? RuntimeAutoBindingScanner.DefaultExcludePatterns);
            List<string> scanIncludes = null;
            foreach (var (assembly, types) in FindGeneratedRegistries(includePatterns, excludePatterns))
            {
                var name = assembly.GetName().Name;
                if (types == null)
                {
                    // A registry that does not cover its assembly leaves it to the scan, which must
                    // then reach it: with no include patterns of the caller's, the scanner's
                    // defaults would skip an asmdef (or Assembly-CSharp-firstpass) whose registry
                    // was the only thing that found it. An exact name is an exact-match pattern.
                    if (includePatterns == null)
                        (scanIncludes ??= new List<string>(RuntimeAutoBindingScanner.DefaultIncludePatterns)).Add(name);
                    continue;
                }

                RuntimeAutoBindingScanner.AddEntries(assembly, types, entries);
                // The scan skips what the list covered.
                scanExcludes.Add(name);
            }

            entries.AddRange(RuntimeAutoBindingScanner.ScanAssemblies((IReadOnlyList<string>)scanIncludes ?? includePatterns, scanExcludes));
            RuntimeAutoBindingScanner.RegisterEntries(builder, entries);
            return builder;
        }

        public static IContainerBuilder RegisterAutoBindingsRuntime(
            this IContainerBuilder builder,
            IReadOnlyList<string> includePatterns = null,
            IReadOnlyList<string> excludePatterns = null)
        {
            RuntimeAutoBindingScanner.RegisterAll(builder, includePatterns, excludePatterns);
            return builder;
        }

        // The type the source generator emits into every assembly that has [AutoRegister*] types.
        private const string GeneratedRegistryName = "Strada.Generated.StradaGeneratedRegistry";

        /// <summary>
        /// The assemblies with a generated registry, ordered by assembly name: with the list of
        /// every attributed type they contain, or with null when the registry does not cover
        /// them (or cannot be read) and the assembly is left to the scan.
        /// </summary>
        /// <remarks>
        /// One <c>Assembly.GetType(name)</c> per assembly, never <c>GetTypes()</c>. A registry
        /// exists only where the assembly opted in with an attribute, so with no include patterns
        /// every assembly's registry is used (an asmdef named <c>MyStudio.Gameplay</c> must not
        /// yield nothing); given patterns, they apply as they do to the scanner. Exclude patterns
        /// always apply, the scanner's defaults when none are given. A registry that does not
        /// cover its assembly (an attributed type it cannot name, or one from a generator that
        /// predates the list) leaves that assembly to the scan.
        /// </remarks>
        private static List<(Assembly Assembly, Type[] Types)> FindGeneratedRegistries(
            IReadOnlyList<string> includePatterns,
            IReadOnlyList<string> excludePatterns)
        {
            excludePatterns ??= RuntimeAutoBindingScanner.DefaultExcludePatterns;
            var found = new List<(Assembly, Type[])>();

            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic) continue;
                var name = assembly.GetName().Name;
                if (includePatterns != null && !RuntimeAutoBindingScanner.MatchesAnyPattern(name, includePatterns))
                    continue;
                if (RuntimeAutoBindingScanner.MatchesAnyPattern(name, excludePatterns))
                    continue;

                try
                {
                    var registryType = assembly.GetType(GeneratedRegistryName, throwOnError: false);
                    if (registryType == null) continue;

                    var covers = registryType.GetProperty("CoversAllAttributedTypes");
                    var list = registryType.GetProperty("AttributedTypes");
                    var types = covers != null && list != null && (bool)covers.GetValue(null)
                        ? list.GetValue(null) as Type[]
                        : null;
                    found.Add((assembly, types));
                }
                catch (Exception ex) when (
                    ex is TypeLoadException ||
                    ex is ReflectionTypeLoadException ||
                    ex is FileNotFoundException ||
                    ex is FileLoadException ||
                    ex is BadImageFormatException ||
                    ex is TargetInvocationException)
                {
                    // That assembly is left to the scanner, which reports it in its own terms.
                    Debug.LogWarning($"Strada generated registry in '{name}' could not be read. {ex.Message}");
                    found.Add((assembly, null));
                }
            }

            found.Sort(static (a, b) => string.CompareOrdinal(a.Item1.GetName().Name, b.Item1.GetName().Name));
            return found;
        }

        /// <summary>
        /// The number of entries the most recent RegisterAutoBindings / RegisterAutoBindingsRuntime
        /// pass registered, after its filters. Before any pass, what the scanner has cached.
        /// </summary>
        public static int GetAutoBindingCount()
        {
            var last = RuntimeAutoBindingScanner.LastRegisteredCount;
            return last >= 0 ? last : RuntimeAutoBindingScanner.GetCachedCount();
        }
    }
}
