using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Strada.Core.DotnetTests.Support;

namespace Strada.Core.DotnetTests.Templates
{
    /// <summary>
    /// DOC-01: the messaging examples in README.md and Documentation~/Messaging.md compile
    /// (and, since Faz 2, the allocation-free query samples in Documentation~/ECS.md)
    /// against the real Strada.Core.dll. They used to name a MessageBus, RegisterCommandHandler
    /// and pooled ICommand objects that do not exist. Each sample is a fenced csharp block
    /// that starts with a marker comment; top-level type declarations are hoisted and the
    /// statements are wrapped in a method. Needs the Unity toolchain, like the template tests.
    /// </summary>
    [TestFixture]
    public class DocumentationSnippetTests
    {
        const string Marker = "// doc-sample: compiles";

        // Every document here has at least one marked sample. The DI, TimerService, Sync and
        // StateMachine guides joined in the December 2026 audit (Faz 1 acceptance); most of
        // their samples are still fragments that only read in context and are not marked.
        static readonly string[] Documents =
        {
            "README.md", "Documentation~/Messaging.md", "Documentation~/Modules.md", "Documentation~/Migration-LegacyModules.md",
            "Documentation~/DI.md", "Documentation~/TimerService.md", "Documentation~/Sync.md", "Documentation~/StateMachine.md", "Documentation~/ECS.md",
        };

        static string RepoRoot()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null && !File.Exists(Path.Combine(dir.FullName, "package.json"))) dir = dir.Parent;
            Assert.That(dir, Is.Not.Null, "package.json not found above the test directory");
            return dir.FullName;
        }

        static IEnumerable<TestCaseData> Samples()
        {
            foreach (var relative in Documents)
            {
                var text = File.ReadAllText(Path.Combine(RepoRoot(), relative));
                int n = 0;
                foreach (Match m in Regex.Matches(text, "```csharp\\r?\\n(.*?)```", RegexOptions.Singleline))
                {
                    var body = m.Groups[1].Value;
                    if (!body.StartsWith(Marker, StringComparison.Ordinal)) continue;
                    n++;
                    yield return new TestCaseData(relative, body).SetName($"{{m}}({relative}#{n})");
                }
            }
        }

        [Test]
        public void EveryDocumentHasAtLeastOneMarkedSample()
        {
            var files = Samples().Select(c => (string)c.Arguments[0]).Distinct().ToList();
            Assert.That(files, Is.SupersetOf(Documents));
        }

        [TestCaseSource(nameof(Samples))]
        public void Sample_Compiles(string file, string body)
        {
            var references = FrameworkReferences.RequireRuntime();

            var source = ToCompilationUnit(body);

            var errors = FrameworkReferences.Compile(new[] { ($"{file}.sample.cs", source) }, references);
            if (errors.Count > 0)
                Assert.Fail($"{file}: {errors.Count} compiler error(s):\n" + string.Join("\n", errors.Select(e => e.GetMessage())) + "\n\n" + source);
        }

        /// <summary>
        /// Turns a sample into one compilation unit: using directives first, then assembly- and
        /// module-level attributes, then the top-level types (with the attributes written above
        /// them), then every other line as the body of a method.
        /// </summary>
        /// <remarks>
        /// M08-26: an attribute at column 0 used to wait for the next type declaration whatever
        /// came between, so a trailing one vanished and one above a statement was moved onto an
        /// unrelated later type. Now an attribute that is not followed by a type stays where it
        /// was written, among the statements, where the compiler judges it like any other line.
        /// </remarks>
        internal static string ToCompilationUnit(string body)
        {
            var usings = new List<string>();
            var assemblyAttributes = new List<string>();
            var types = new List<string>();
            var statements = new List<string>();
            var lines = body.Replace("\r\n", "\n").Split('\n');
            var pendingAttributes = new List<string>();
            for (int i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                // `using var x = ...;` is a statement, not a directive.
                if (line.StartsWith("using ", StringComparison.Ordinal) && !line.StartsWith("using var ", StringComparison.Ordinal)
                    && line.TrimEnd().EndsWith(";")) { usings.Add(line); continue; }
                if (Regex.IsMatch(line, @"^\[\s*(assembly|module)\s*:")) { assemblyAttributes.Add(line); continue; }
                // An attribute at column 0 belongs to the type declaration that follows it.
                if (line.StartsWith("[", StringComparison.Ordinal) && line.TrimEnd().EndsWith("]")) { pendingAttributes.Add(line); continue; }
                // A type declaration at column 0 runs to the matching closing brace at column 0
                // (or is a one-liner).
                if (Regex.IsMatch(line, @"^(public |internal )?(sealed |static |abstract )*(class|struct|interface|enum|record) "))
                {
                    var block = new List<string> { line };
                    if (!(line.Contains("{") && line.TrimEnd().EndsWith("}")))
                    {
                        while (++i < lines.Length) { block.Add(lines[i]); if (lines[i].StartsWith("}", StringComparison.Ordinal)) break; }
                    }
                    block.InsertRange(0, pendingAttributes);
                    pendingAttributes.Clear();
                    types.Add(string.Join("\n", block));
                    continue;
                }
                // Blank and comment lines may sit between an attribute and its type; any other
                // line means the attributes were not a type's, so they stay in place.
                var trimmed = line.Trim();
                if (pendingAttributes.Count > 0 && trimmed.Length > 0 && !trimmed.StartsWith("//", StringComparison.Ordinal))
                {
                    statements.AddRange(pendingAttributes);
                    pendingAttributes.Clear();
                }
                statements.Add(line);
            }
            statements.AddRange(pendingAttributes);

            return string.Join("\n", usings) + "\nusing System;\nusing UnityEngine;\n"
                + (assemblyAttributes.Count > 0 ? string.Join("\n", assemblyAttributes) + "\n" : "")
                + string.Join("\n\n", types)
                + "\n\npublic class __DocSample\n{\n    void Run()\n    {\n" + string.Join("\n", statements.Select(s => "        " + s)) + "\n    }\n"
                + "    void SpawnEnemyAt(float x, float y) { }\n    void SpawnAt(float x, float y) { }\n    void HandleDamage(object e) { }\n}\n";
        }

        [Test]
        public void AnAttributeThatIsNotAType_StaysWhereItWasWritten()
        {
            var source = ToCompilationUnit("[assembly: System.Reflection.AssemblyTitle(\"x\")]\nvar a = 1;\n[Obsolete]\nvoid Local() { }\nclass Later { }\n[Serializable]");

            Assert.That(source, Does.Contain("using UnityEngine;\n[assembly: System.Reflection.AssemblyTitle(\"x\")]\n"),
                "an assembly attribute goes after the usings, before any type");
            Assert.That(source, Does.Contain("        [Obsolete]\n        void Local() { }"),
                "an attribute above a statement stays above it");
            Assert.That(source, Does.Contain("\nclass Later { }"), "the later type gets no attribute it was not written with");
            Assert.That(source, Does.Not.Contain("[Obsolete]\nclass Later"));
            Assert.That(source, Does.Contain("        [Serializable]\n    }"), "a trailing attribute is kept, not dropped");
        }

        [Test]
        public void AnAttributeAboveAType_StillGoesWithIt()
        {
            var source = ToCompilationUnit("[Serializable]\n\n// note\npublic struct Hit { public int Damage; }\nvar h = new Hit();");

            Assert.That(source, Does.Contain("[Serializable]\npublic struct Hit { public int Damage; }"));
            Assert.That(source, Does.Not.Contain("        [Serializable]"));
        }
    }
}
