using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Strada.Core.DotnetTests.Support
{
    /// <summary>
    /// Locates the assemblies a generated module compiles against: the package as Unity built
    /// it (a host project's Library/ScriptAssemblies) and the engine modules of the Unity
    /// installation that built it. Tests that need them call <see cref="Require"/>, which
    /// reports a missing toolchain as an ignored test with the reason, never as a pass.
    ///
    ///   STRADA_BENCH_DIR   host project directory (Tools/ci/assemble-bench-project.sh output)
    ///   UNITY_EDITOR_DIR   Unity.app/Contents (or the editor root on Linux/Windows)
    ///   UNITY              editor executable; UNITY_EDITOR_DIR is derived from it when unset
    /// </summary>
    public static class FrameworkReferences
    {
        /// <summary>
        /// Reports a missing piece of the toolchain. On a developer machine without Unity that
        /// is an ignored test with the reason. Where the toolchain is promised — the Unity CI
        /// job sets STRADA_REQUIRE_TOOLCHAIN=1 after building the host project — it is a
        /// failure, so a broken lookup cannot turn the compilation checks into a green skip.
        /// </summary>
        public static void Missing(string reason)
        {
            if (Environment.GetEnvironmentVariable("STRADA_REQUIRE_TOOLCHAIN") == "1")
                NUnit.Framework.Assert.Fail("toolchain required but unavailable: " + reason);
            NUnit.Framework.Assert.Ignore(reason);
        }

        /// <summary>
        /// Everything a generated module compiles against, editor and test assemblies included
        /// (UnityEditor.dll, nunit.framework.dll): for the generated test files.
        /// </summary>
        public static List<MetadataReference> Require() => Build(editorAndTests: true);

        /// <summary>
        /// What a runtime assembly sees in a player: the package's runtime assemblies and the
        /// engine modules, without UnityEditor.dll or NUnit. Runtime templates and documentation
        /// samples compile against this, so an editor-only API in one fails here instead of
        /// compiling in the editor and breaking the player build (M08-24).
        /// </summary>
        public static List<MetadataReference> RequireRuntime() => Build(editorAndTests: false);

        /// <summary>
        /// The editor's own UnityEngine.CoreModule.dll. An installation ships several copies (one
        /// per player variation under PlaybackEngines); the first one a directory walk yields
        /// differs between machines, so the editor's Managed/UnityEngine copy is preferred and
        /// any other choice is made in a stable, sorted order (M08-57).
        /// </summary>
        public static string FindCoreModule(string editorDir)
        {
            var all = Directory.EnumerateFiles(editorDir, "UnityEngine.CoreModule.dll", SearchOption.AllDirectories)
                .OrderBy(p => p, StringComparer.Ordinal)
                .ToList();
            return all.FirstOrDefault(p => p.Replace('\\', '/').EndsWith("/Managed/UnityEngine/UnityEngine.CoreModule.dll", StringComparison.Ordinal)
                                           && !p.Replace('\\', '/').Contains("/PlaybackEngines/"))
                   ?? all.FirstOrDefault();
        }

        private static List<MetadataReference> Build(bool editorAndTests)
        {
            var bench = Environment.GetEnvironmentVariable("STRADA_BENCH_DIR");
            if (string.IsNullOrEmpty(bench) || !Directory.Exists(Path.Combine(bench, "Library", "ScriptAssemblies")))
                Missing("STRADA_BENCH_DIR is not set to a host project with Library/ScriptAssemblies; generated-source compilation not checked.");

            var editorDir = Environment.GetEnvironmentVariable("UNITY_EDITOR_DIR");
            if (string.IsNullOrEmpty(editorDir))
            {
                var unity = Environment.GetEnvironmentVariable("UNITY");
                if (!string.IsNullOrEmpty(unity))
                {
                    // .../Unity.app/Contents/MacOS/Unity -> .../Unity.app/Contents
                    var dir = Path.GetDirectoryName(unity);
                    if (dir != null && Path.GetFileName(dir) == "MacOS") dir = Path.GetDirectoryName(dir);
                    editorDir = dir;
                }
            }
            if (string.IsNullOrEmpty(editorDir) || !Directory.Exists(editorDir))
                Missing("UNITY_EDITOR_DIR (or UNITY) does not point at a Unity installation; generated-source compilation not checked.");

            var refs = new List<MetadataReference>();

            var scriptAssemblies = Path.Combine(bench, "Library", "ScriptAssemblies");
            foreach (var dll in Directory.GetFiles(scriptAssemblies, "*.dll"))
            {
                var file = Path.GetFileName(dll);
                if (file.Contains(".Tests") || file.Contains(".Editor") || file.Contains(".Benchmarks") || file.Contains(".Stress")) continue;
                refs.Add(MetadataReference.CreateFromFile(dll));
            }
            if (!refs.Any(r => r.Display != null && r.Display.EndsWith("Strada.Core.dll")))
                Missing($"Strada.Core.dll not found under {scriptAssemblies}; open or compile the host project first.");

            var coreModule = FindCoreModule(editorDir);
            if (coreModule == null)
                Missing($"UnityEngine.CoreModule.dll not found under {editorDir}.");
            var engineDir = Path.GetDirectoryName(coreModule);
            foreach (var dll in Directory.GetFiles(engineDir, "UnityEngine*.dll"))
                refs.Add(MetadataReference.CreateFromFile(dll));

            var netstandard = Directory.EnumerateFiles(editorDir, "netstandard.dll", SearchOption.AllDirectories)
                .FirstOrDefault(p => p.Replace('\\', '/').Contains("/NetStandard/ref/"))
                ?? Directory.EnumerateFiles(editorDir, "netstandard.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (netstandard == null)
                Missing($"netstandard.dll not found under {editorDir}.");
            refs.Add(MetadataReference.CreateFromFile(netstandard));
            // The facade forwards to these; Roslyn wants them present for some well-known types.
            foreach (var extra in Directory.GetFiles(Path.GetDirectoryName(netstandard), "*.dll"))
                if (extra != netstandard) refs.Add(MetadataReference.CreateFromFile(extra));

            if (!editorAndTests) return refs;

            // What the generated test files and editor-side templates compile against.
            var editorDll = Path.Combine(Path.GetDirectoryName(coreModule), "..", "UnityEditor.dll");
            if (!File.Exists(editorDll))
                editorDll = Directory.EnumerateFiles(editorDir, "UnityEditor.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (editorDll != null) refs.Add(MetadataReference.CreateFromFile(Path.GetFullPath(editorDll)));
            var nunit = Directory.EnumerateFiles(Path.Combine(bench, "Library", "PackageCache"), "nunit.framework.dll", SearchOption.AllDirectories).FirstOrDefault();
            if (nunit != null)
            {
                refs.Add(MetadataReference.CreateFromFile(nunit));
                // Unity's NUnit is a .NET Framework build that names mscorlib 4.0; the
                // netstandard compatibility shim Unity ships resolves that reference.
                var mscorlib = Directory.EnumerateFiles(editorDir, "mscorlib.dll", SearchOption.AllDirectories)
                    .FirstOrDefault(p => p.Replace('\\', '/').Contains("/NetStandard/"));
                if (mscorlib != null) refs.Add(MetadataReference.CreateFromFile(mscorlib));
            }

            return refs;
        }

        /// <summary>Directories to probe when the editor assembly needs a dependency at runtime.</summary>
        public static IEnumerable<string> ProbeDirectories(string bench, string editorDir)
        {
            yield return Path.Combine(bench, "Library", "ScriptAssemblies");
            var coreModule = FindCoreModule(editorDir);
            if (coreModule != null)
            {
                yield return Path.GetDirectoryName(coreModule);
                yield return Path.GetFullPath(Path.Combine(Path.GetDirectoryName(coreModule), ".."));
            }
        }

        /// <summary>Compiles the sources as one assembly and returns the error diagnostics.</summary>
        public static List<Diagnostic> Compile(IEnumerable<(string path, string source)> sources, List<MetadataReference> references)
        {
            var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s.source, new CSharpParseOptions(LanguageVersion.CSharp9), path: s.path)).ToList();
            var compilation = CSharpCompilation.Create(
                "GeneratedModule",
                trees,
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: true));
            return compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        }
    }
}
