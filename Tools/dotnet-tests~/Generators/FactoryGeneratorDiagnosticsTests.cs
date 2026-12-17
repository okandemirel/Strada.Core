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
    public sealed class AutoRegisterAttribute : System.Attribute { public System.Type As { get; set; } public bool RegisterSelf { get; set; } }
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

        // --- M08-04: the generator takes the constructor the container takes -----------------

        [Test]
        public void TheGreediestSuppliableConstructor_IsUsed_WhenAGreedierOneTakesAValue()
        {
            // Review round 2, #5: as at 4f6872f, and as the container now chooses too.
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public class Dep { }
[AutoRegister] public class Configured { public Configured(Dep dep) { } public Configured(Dep dep, int capacity) { } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("global::Dep d0 = c.Resolve<global::Dep>();"));
            Assert.That(generated, Does.Contain("new global::Configured(d0)"));
        }

        [Test]
        public void ACopyConstructor_ThatIsTheOnlySuppliableOne_IsUsed_AndTheContainerReportsTheCycle()
        {
            // The generator and the container pick the same constructor. That it is a copy
            // constructor is a cycle, which the container reports (ContainerBuildValidationTests).
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
[AutoRegister] public class A { public A(int n, string s) { } public A(A copy) { } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("global::A d0 = c.Resolve<global::A>();"));
            Assert.That(generated, Does.Contain("new global::A(d0)"));
        }

        [Test]
        public void AmongEquallyGreedyConstructors_TheFirstSuppliableOne_IsUsed()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public interface IDep { }
[AutoRegister] public class Service { public Service(int count) { } public Service(IDep dep) { } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("global::IDep d0 = c.Resolve<global::IDep>();"));
            Assert.That(generated, Does.Contain("new global::Service(d0)"));
        }

        // --- AUTOREGISTER-WRAP: only the constructor's own exception is wrapped -------------

        [Test]
        public void TheFactory_ResolvesDependenciesOutsideTheTry_AndWrapsOnlyTheConstructorCall()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public class A { } public class B { }
[AutoRegister] public class Service { public Service(A a, B b) { } }");

            Assert.That(diagnostics.Ids, Is.Empty);
            var a = generated.IndexOf("global::A d0 = c.Resolve<global::A>();", StringComparison.Ordinal);
            var b = generated.IndexOf("global::B d1 = c.Resolve<global::B>();", StringComparison.Ordinal);
            var call = generated.IndexOf("try { return new global::Service(d0, d1); }", StringComparison.Ordinal);
            Assert.That(a, Is.GreaterThanOrEqualTo(0));
            Assert.That(b, Is.GreaterThan(a), "dependencies resolve in parameter order");
            Assert.That(call, Is.GreaterThan(b), "and before the try, so their failures are not wrapped");
            Assert.That(generated, Does.Contain("catch (global::System.Exception e) { throw new global::System.Reflection.TargetInvocationException(e); }"));
        }

        // --- M08-05: a factory is registered under the implementation type only -------------

        [Test]
        public void AConcreteAsType_GetsNoFactoryOfItsOwn()
        {
            var (diagnostics, generated) = Run(@"
using Strada.Core.DI.Attributes;
public class Shape { }
[AutoRegister(As = typeof(Shape))] public class Fancy : Shape { }");

            Assert.That(diagnostics.Ids, Is.Empty);
            Assert.That(generated, Does.Contain("DirectFactory<global::Fancy>.Register("));
            Assert.That(generated, Does.Not.Contain("DirectFactory<global::Shape>"),
                "a factory under Shape made every Register<Shape>() build a Fancy");
        }

        // --- B4: the output compiles in an assembly with no engine references -----------------

        // What the generated file references from Strada.Core, stubbed: the real types cannot be
        // compiled here without UnityEngine, which is the point of these tests.
        const string FrameworkStubs = @"
namespace Strada.Core.DI
{
    public enum Lifetime { Transient, Singleton, Scoped }
    public interface IContainer { T Resolve<T>() where T : class; }
    public interface IContainerBuilder
    {
        IContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class;
        IContainerBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton)
            where TInterface : class where TImplementation : class, TInterface;
    }
    public static class DirectFactory<T> where T : class
    {
        public static void Register(System.Func<IContainer, T> factory) { }
        public static void Clear() { }
    }
    public sealed class ContainerBuilder : IContainerBuilder
    {
        public ContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class => this;
        public ContainerBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton)
            where TInterface : class where TImplementation : class, TInterface => this;
        public ContainerBuilder RegisterAlias<TAlias, TTarget>() where TAlias : class where TTarget : class, TAlias => this;
        IContainerBuilder IContainerBuilder.Register<T>(Lifetime lifetime) => this;
        IContainerBuilder IContainerBuilder.Register<TInterface, TImplementation>(Lifetime lifetime) => this;
    }
}
namespace Strada.Core.DI.Attributes
{
    [System.AttributeUsage(System.AttributeTargets.Class)]
    public sealed class ServiceAttribute : System.Attribute { }
}";

        const string EngineStubs = @"
namespace UnityEngine.Scripting
{
    public sealed class PreserveAttribute : System.Attribute { }
}
namespace UnityEngine
{
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public sealed class RuntimeInitializeOnLoadMethodAttribute : System.Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
}";

        /// <summary>Runs the generator and returns the errors of the compilation it produced.</summary>
        static (List<string> errors, string generated) Compile(bool withEngine, string source)
        {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "mscorlib.dll" || Path.GetFileName(p) == "netstandard.dll")
                .Select(p => MetadataReference.CreateFromFile(p))
                .ToList();

            var trees = new List<SyntaxTree> { CSharpSyntaxTree.ParseText(Attributes), CSharpSyntaxTree.ParseText(FrameworkStubs), CSharpSyntaxTree.ParseText(source) };
            if (withEngine) trees.Add(CSharpSyntaxTree.ParseText(EngineStubs));

            var compilation = CSharpCompilation.Create(
                "GeneratorHost", trees, references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var driver = CSharpGeneratorDriver.Create(new StradaFactoryGenerator());
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

            var errors = output.GetDiagnostics()
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.Id + ": " + d.GetMessage())
                .ToList();
            var generated = string.Join("\n---\n", output.SyntaxTrees.Skip(trees.Count).Select(t => t.ToString()));
            return (errors, generated);
        }

        // Review round 1, item 4: RegisterAll registered a RegisterSelf type twice, so the
        // interface and the concrete type resolved two different singletons.
        [Test]
        public void RegisterSelf_IsEmittedAsOneRegistrationAndAnAlias_ForAContainerBuilder()
        {
            var (errors, generated) = Compile(withEngine: false, @"
public interface IBoard { }
[Strada.Core.DI.Attributes.AutoRegister(As = typeof(IBoard), RegisterSelf = true)] public class Board : IBoard { }
[Strada.Core.DI.Attributes.AutoRegister(As = typeof(IBoard), RegisterSelf = true)] public class OtherBoard : IBoard { }");

            Assert.That(errors, Is.Empty, "two RegisterSelf types in one RegisterAll compile");
            Assert.That(generated, Does.Contain("builder as ContainerBuilder;"));
            Assert.That(generated, Does.Contain(".Register<global::Board>("));
            Assert.That(generated, Does.Contain(".RegisterAlias<global::IBoard, global::Board>();"));
        }

        [Test]
        public void AServiceOnlyAssembly_WithoutEngineReferences_Compiles()
        {
            var (errors, generated) = Compile(withEngine: false, @"
[Strada.Core.DI.Attributes.Service] public class OnlyAService { }");

            Assert.That(generated, Does.Contain("StradaGeneratedRegistry"), "precondition: the registry is emitted");
            Assert.That(errors, Is.Empty);
            Assert.That(generated, Does.Not.Contain("UnityEngine"));
            Assert.That(generated, Does.Not.Contain("StradaGeneratedInitializer"), "no factories, so no initializer");
        }

        [Test]
        public void FactoriesWithoutEngineReferences_Compile()
        {
            var (errors, generated) = Compile(withEngine: false, @"
[Strada.Core.DI.Attributes.AutoRegister] public class Factoried { }");

            Assert.That(generated, Does.Contain("Factoried"), "precondition: the factory is emitted");
            Assert.That(errors, Is.Empty);
            Assert.That(generated, Does.Not.Contain("UnityEngine"));
        }

        [Test]
        public void WithTheEngine_TheRegistryIsPreserved_AndTheFactoriesRegisterOnLoad()
        {
            var (errors, generated) = Compile(withEngine: true, @"
[Strada.Core.DI.Attributes.AutoRegister] public class Factoried { }");

            Assert.That(errors, Is.Empty);
            Assert.That(generated, Does.Contain("[UnityEngine.Scripting.Preserve]\n    public static class StradaGeneratedRegistry").Or.Contain("[UnityEngine.Scripting.Preserve]\r\n    public static class StradaGeneratedRegistry"));
            Assert.That(generated, Does.Contain("[UnityEngine.RuntimeInitializeOnLoadMethod("));
        }

        [Test]
        public void WithTheEngine_AServiceOnlyAssembly_GetsNoEmptyInitializer()
        {
            var (errors, generated) = Compile(withEngine: true, @"
[Strada.Core.DI.Attributes.Service] public class OnlyAService { }");

            Assert.That(errors, Is.Empty);
            Assert.That(generated, Does.Contain("[UnityEngine.Scripting.Preserve]"));
            Assert.That(generated, Does.Not.Contain("StradaGeneratedInitializer"));
        }
    }
}
