using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Strada.SourceGeneration;

namespace Strada.Core.DotnetTests.Generators
{
    /// <summary>
    /// SG-02: two shapes passed the factory generator's checks and produced a factory that
    /// did not compile, with nothing pointing at the cause: a constructor parameter passed
    /// by ref/in/out (CS1620 in the generated file) and a private nested type (CS0122).
    /// Both are now refused with their own diagnostic, alongside the existing STRADA001-004.
    /// </summary>
    [TestFixture]
    public class FactoryGeneratorDiagnosticsTests
    {
        // The attribute the generator keys on, in the namespace it looks for. The real one
        // lives in Runtime/DI/Attributes and cannot be compiled here without UnityEngine.
        const string Attributes = @"
namespace Strada.Core.DI.Attributes
{
    [System.AttributeUsage(System.AttributeTargets.Class)]
    public sealed class AutoRegisterAttribute : System.Attribute { }
}";

        static (ImmutableArrayView diagnostics, string generated) Run(string source)
        {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "mscorlib.dll" || Path.GetFileName(p) == "netstandard.dll")
                .Select(p => MetadataReference.CreateFromFile(p))
                .ToList();

            var compilation = CSharpCompilation.Create(
                "GeneratorHost",
                new[] { CSharpSyntaxTree.ParseText(Attributes), CSharpSyntaxTree.ParseText(source) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var driver = CSharpGeneratorDriver.Create(new StradaFactoryGenerator());
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var diagnostics);

            var generated = string.Join("\n---\n", output.SyntaxTrees.Skip(2).Select(t => t.ToString()));
            return (new ImmutableArrayView(diagnostics.Select(d => d.Id).ToList()), generated);
        }

        public sealed class ImmutableArrayView
        {
            public readonly List<string> Ids;
            public ImmutableArrayView(List<string> ids) => Ids = ids;
        }

        [Test]
        public void ByRefConstructorParameter_IsRefusedWithSTRADA005()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public interface IDep { }
[AutoRegister] public class Service { public Service(ref IDep dep) { } }");

            Assert.That(diagnostics.Ids, Is.EqualTo(new[] { "STRADA005" }));
            Assert.That(generated, Does.Not.Contain("new global::Service("), "no factory may be emitted for a refused type");
        }

        [Test]
        public void InParameter_IsRefusedWithSTRADA005()
        {
            var (diagnostics, _) = Run(@"
using Strada.Core.DI.Attributes;
public interface IDep { }
[AutoRegister] public class Service { public Service(in IDep dep) { } }");

            Assert.That(diagnostics.Ids, Is.EqualTo(new[] { "STRADA005" }));
        }

        [Test]
        public void ValueTypeParameter_StillReportsSTRADA003_NotByRef()
        {
            var (diagnostics, _) = Run(@"
using Strada.Core.DI.Attributes;
[AutoRegister] public class Service { public Service(int count) { } }");

            Assert.That(diagnostics.Ids, Is.EqualTo(new[] { "STRADA003" }));
        }

        [Test]
        public void PrivateNestedType_IsRefusedWithSTRADA006()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public class Outer { [AutoRegister] private class Hidden { } }");

            Assert.That(diagnostics.Ids, Is.EqualTo(new[] { "STRADA006" }));
            Assert.That(generated, Does.Not.Contain("Hidden"));
        }

        [Test]
        public void ProtectedNestedInAPrivateContainer_IsRefusedWithSTRADA006()
        {
            var (diagnostics, _) = Run(@"
using Strada.Core.DI.Attributes;
public class Outer { private class Mid { [AutoRegister] public class Leaf { } } }");

            Assert.That(diagnostics.Ids, Is.EqualTo(new[] { "STRADA006" }));
        }

        [Test]
        public void ProtectedInternalNestedType_IsAccepted()
        {
            // Reachable from the same assembly, which is where the factory is emitted.
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public class Outer { [AutoRegister] protected internal class Inner { } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("Outer.Inner"));
        }

        [Test]
        public void InternalNestedType_IsAccepted()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public interface IDep { }
public class Outer { [AutoRegister] internal class Inner { public Inner(IDep dep) { } } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("Outer.Inner"));
        }

        [Test]
        public void AByValueOverload_WinsOverAByRefOne()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public interface IDep { }
[AutoRegister] public class Service { public Service(ref IDep dep) { } public Service(IDep dep) { } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("Service"));
        }
    }
}
