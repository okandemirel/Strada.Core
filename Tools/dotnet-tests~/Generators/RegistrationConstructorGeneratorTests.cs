using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Strada.Core.DotnetTests.Support;
using Strada.SourceGeneration;

namespace Strada.Core.DotnetTests.Generators
{
    /// <summary>
    /// Faz 12: a type registered with a plain closed Register&lt;T&gt;() (and the other generic
    /// registration calls) gets a generated constructor call, which the container uses instead of
    /// ConstructorInfo.Invoke where it compiles no code at run time (IL2CPP). It must be emitted
    /// only where it is provably the container's own call, must compile wherever it is emitted,
    /// and must be skipped in every other case.
    /// </summary>
    [TestFixture]
    public class RegistrationConstructorGeneratorTests
    {
        // The registration surface the generator keys on, in the namespaces it looks for. The real
        // types live in Runtime/ and cannot be compiled here without UnityEngine; one case below
        // compiles against the real assemblies instead. GeneratedConstructors records what it is
        // given, so a test can run the generated code.
        const string Stubs = @"
namespace Strada.Core.DI
{
    public enum Lifetime { Transient, Singleton, Scoped }
    public interface IContainer { }
    public interface IContainerBuilder
    {
        IContainerBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton) where TInterface : class where TImplementation : class, TInterface;
        IContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class;
    }
    public sealed class ContainerBuilder : IContainerBuilder
    {
        public ContainerBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton) where TInterface : class where TImplementation : class, TInterface => this;
        public ContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class => this;
        public ContainerBuilder RegisterFactory<T>(System.Func<IContainer, T> factory, Lifetime lifetime = Lifetime.Transient) where T : class => this;
        public ContainerBuilder RegisterInstance<T>(T instance) where T : class => this;
        IContainerBuilder IContainerBuilder.Register<TInterface, TImplementation>(Lifetime lifetime) => this;
        IContainerBuilder IContainerBuilder.Register<T>(Lifetime lifetime) => this;
    }
    public interface IScopeBuilder
    {
        IScopeBuilder Register<T>(Lifetime lifetime = Lifetime.Scoped) where T : class;
        IScopeBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Scoped) where TInterface : class where TImplementation : class, TInterface;
    }
    public static class GeneratedConstructors
    {
        public static readonly System.Collections.Generic.Dictionary<System.Type, (System.Func<object[], object> Construct, System.Type[] Parameters)> Registered = new();
        public static void Register(System.Type type, System.Func<object[], object> construct, params System.Type[] parameterTypes) => Registered[type] = (construct, parameterTypes);
        public static void Clear(System.Type type) => Registered.Remove(type);
    }
}
namespace Strada.Core.Modules
{
    using Strada.Core.DI;
    public interface IModuleBuilder
    {
        IModuleBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class;
        IModuleBuilder RegisterService<T>() where T : class;
        IModuleBuilder RegisterController<T>() where T : class;
        IModuleBuilder RegisterModel<TInterface, TImplementation>() where TInterface : class where TImplementation : class, TInterface;
        IModuleBuilder RegisterFactory<T>(System.Func<object, T> factory, Lifetime lifetime = Lifetime.Singleton) where T : class;
        IModuleBuilder RegisterFactory<TInterface, TImplementation>() where TInterface : class where TImplementation : class, TInterface;
    }
}";

        sealed class Result
        {
            public string Generated;
            public List<Diagnostic> Errors;
            public CSharpCompilation Output;
        }

        static List<MetadataReference> BclReferences() =>
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "mscorlib.dll" || Path.GetFileName(p) == "netstandard.dll")
                .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
                .ToList();

        static Result Run(string source, IEnumerable<MetadataReference> extra = null, string assemblyName = "GeneratorHost", bool stubs = true, bool unsafeCode = false,
            LanguageVersion language = LanguageVersion.CSharp9)
        {
            var parse = new CSharpParseOptions(language);
            var trees = new List<SyntaxTree>();
            trees.Add(CSharpSyntaxTree.ParseText(source, parse, path: "Consumer.cs"));
            // The stubs are a referenced Strada.Core, as a consumer's compilation sees the package.
            var references = BclReferences().Concat(extra ?? Enumerable.Empty<MetadataReference>());
            if (stubs) references = references.Concat(new[] { StubLibrary() });
            var compilation = CSharpCompilation.Create(
                assemblyName, trees, references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, allowUnsafe: unsafeCode));

            var driver = CSharpGeneratorDriver.Create(new ISourceGenerator[] { new RegistrationConstructorGenerator().AsSourceGenerator() }, parseOptions: parse);
            var before = compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            Assert.That(before.Select(e => e.ToString()), Is.Empty, "the input must compile before generation");
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);
            Assert.That(generatorDiagnostics, Is.Empty, "the generator itself must not fail");

            var generated = string.Join("\n---\n", output.SyntaxTrees.Skip(trees.Count).Select(t => t.ToString()));
            var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
            return new Result { Generated = generated, Errors = errors, Output = (CSharpCompilation)output };
        }

        static byte[] s_stubImage;
        static byte[] StubImage() => s_stubImage ??= Image(Stubs, "Strada.Core");
        static MetadataReference StubLibrary() => MetadataReference.CreateFromImage(StubImage());

        // Unity's initializer attribute where Unity defines it.
        const string UnityStubs = @"
namespace UnityEngine
{
    public enum RuntimeInitializeLoadType { AfterSceneLoad, BeforeSceneLoad, AfterAssembliesLoaded, BeforeSplashScreen, SubsystemRegistration }
    [System.AttributeUsage(System.AttributeTargets.Method)]
    public class RuntimeInitializeOnLoadMethodAttribute : System.Attribute
    {
        public RuntimeInitializeOnLoadMethodAttribute() { }
        public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType loadType) { }
    }
}";
        static MetadataReference UnityCoreModule() => Library(UnityStubs, "UnityEngine.CoreModule");

        static void AssertCompiles(Result r) =>
            Assert.That(r.Errors.Select(e => e.ToString()), Is.Empty, "the generated file must compile:\n" + r.Generated);

        static string Registration(Result r, string type)
        {
            var line = r.Generated.Split('\n').FirstOrDefault(l => l.Contains("GeneratedConstructors.Register(typeof(" + type + ")"));
            return line?.Trim();
        }

        static string[] RegisteredParameters(Result r, string type)
        {
            var line = Registration(r, type);
            Assert.That(line, Is.Not.Null, type + " must get a generated constructor call:\n" + r.Generated);
            // ...Register(typeof(T), NewN, typeof(A), typeof(B));
            return line.Split(new[] { ", typeof(" }, StringSplitOptions.None).Skip(1)
                .Select(p => p.Substring(0, p.LastIndexOf(')')).TrimEnd(')'))
                .ToArray();
        }

        // ---- emitted ------------------------------------------------------------------------

        [Test]
        public void PlainRegister_OfAConcreteType_EmitsACallThatCompiles()
        {
            var r = Run(@"
using Strada.Core.DI;
public interface IDep { }
public class Dep : IDep { }
public class Service { public Service(IDep dep) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Dep>(); b.Register<Service>(Lifetime.Transient); } }");

            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Service"), Is.EqualTo(new[] { "global::IDep" }));
            Assert.That(RegisteredParameters(r, "global::Dep"), Is.Empty);
            Assert.That(r.Generated, Does.Contain("new global::Service(p0)"));
        }

        [Test]
        public void EveryRegistrationSurface_IsRecognised_AndTheImplementationIsTheLastTypeArgument()
        {
            var r = Run(@"
using Strada.Core.DI;
using Strada.Core.Modules;
public interface IA { } public class A : IA { }
public interface IB { } public class B : IB { }
public class C { } public class D { } public class E { } public class F { }
public interface IG { } public class G : IG { }
public static class Setup
{
    public static void Configure(ContainerBuilder b, IContainerBuilder ib, IScopeBuilder sb, IModuleBuilder mb)
    {
        b.Register<IA, A>();
        ib.Register<IB, B>(Lifetime.Scoped);
        sb.Register<C>();
        mb.RegisterService<D>();
        mb.RegisterController<E>();
        ib?.Register<F>();
        mb.RegisterModel<IG, G>();
    }
}");
            AssertCompiles(r);
            foreach (var type in new[] { "A", "B", "C", "D", "E", "F", "G" })
                Assert.That(Registration(r, "global::" + type), Is.Not.Null, type + "\n" + r.Generated);
            foreach (var key in new[] { "IA", "IB", "IG" })
                Assert.That(Registration(r, "global::" + key), Is.Null, "a service key is not what the container constructs: " + key);
        }

        [Test]
        public void NamespacedAndNestedPublicOrInternalTypes_AreEmitted()
        {
            var r = Run(@"
using Strada.Core.DI;
namespace Game.Things
{
    public class Outer { public class Inner { } internal class Internal { } protected internal class Pi { } }
    public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Outer.Inner>(); b.Register<Outer.Internal>(); b.Register<Outer.Pi>(); } }
}");
            AssertCompiles(r);
            Assert.That(Registration(r, "global::Game.Things.Outer.Inner"), Is.Not.Null);
            Assert.That(Registration(r, "global::Game.Things.Outer.Internal"), Is.Not.Null);
            Assert.That(Registration(r, "global::Game.Things.Outer.Pi"), Is.Not.Null);
        }

        [Test]
        public void ATypeRegisteredTwice_GetsOneCall()
        {
            var r = Run(@"
using Strada.Core.DI;
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b, IScopeBuilder s) { b.Register<A>(); b.Register<A>(Lifetime.Transient); s.Register<A>(); } }");
            AssertCompiles(r);
            Assert.That(r.Generated.Split('\n').Count(l => l.Contains("Register(typeof(global::A)")), Is.EqualTo(1));
        }

        [Test]
        public void NoRegistrationCall_EmitsNothing()
        {
            var r = Run(@"public class A { }");
            Assert.That(r.Generated, Is.Empty);
        }

        [Test]
        public void WithoutTheRuntimeEntryPoint_NothingIsEmitted()
        {
            // An assembly compiled against a Strada.Core that predates GeneratedConstructors.
            var r = Run(Stubs.Replace("public static class GeneratedConstructors", "public static class SomethingElse") + @"
public class A { }
public static class Setup { public static void Configure(Strada.Core.DI.ContainerBuilder b) { b.Register<A>(); } }", stubs: false);
            Assert.That(r.Generated, Is.Empty);
            AssertCompiles(r);
        }

        // ---- constructor selection: the container's rule -----------------------------------

        [Test]
        public void SeveralConstructors_TheGreediestSuppliableOneIsCalled()
        {
            var r = Run(@"
using Strada.Core.DI;
public class A { } public class B { }
public class Multi
{
    public Multi() { }
    public Multi(A a) { }
    public Multi(A a, B b) { }
    public Multi(A a, B b, int count) { }      // greedier, but an int cannot be resolved
    private Multi(A a, B b, A c, B d) { }     // greediest, but not public
}
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Multi>(); } }");
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Multi"), Is.EqualTo(new[] { "global::A", "global::B" }));
        }

        [Test]
        public void InjectOnALessGreedyConstructor_IsIgnored_AsTheContainerIgnoresIt()
        {
            var r = Run(@"
using Strada.Core.DI;
namespace Strada.Core.DI.Attributes { [System.AttributeUsage(System.AttributeTargets.Constructor | System.AttributeTargets.Method | System.AttributeTargets.Field | System.AttributeTargets.Property)] public sealed class InjectAttribute : System.Attribute { } }
public class A { } public class B { }
public class Marked
{
    [Strada.Core.DI.Attributes.Inject] public Marked(A a) { }
    public Marked(A a, B b) { }
}
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Marked>(); } }");
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Marked"), Is.EqualTo(new[] { "global::A", "global::B" }));
        }

        [Test]
        public void EquallyGreedyConstructors_TheFirstDeclaredIsCalled()
        {
            var r = Run(@"
using Strada.Core.DI;
public class A { } public class B { }
public class Tie { public Tie(B b) { } public Tie(A a) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Tie>(); } }");
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Tie"), Is.EqualTo(new[] { "global::B" }));
        }

        [Test]
        public void ArrayGenericAndNullableAnnotatedParameters_AreNamedAsTheirRuntimeTypes()
        {
            var r = Run(@"
#nullable enable
using Strada.Core.DI;
using System.Collections.Generic;
public class A { }
public class Shapes { public Shapes(A[] all, IList<A> list, A? maybe, object o, string s) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Shapes>(); } }");
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Shapes"), Is.EqualTo(new[]
            {
                "global::A[]", "global::System.Collections.Generic.IList<global::A>", "global::A", "object", "string",
            }));
        }

        // ---- the generated call behaves as ConstructorInfo.Invoke does -----------------------

        [Test]
        public void TheGeneratedCall_BuildsWithTheGivenArguments_AndWrapsOnlyTheConstructorsOwnException()
        {
            var r = Run(@"
using Strada.Core.DI;
public class A { }
public class Built { public readonly A Dep; public Built(A a) { Dep = a; } }
public class Throws { public static readonly System.InvalidOperationException Thrown = new System.InvalidOperationException(""boom""); public Throws(A a) { throw Thrown; } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Built>(); b.Register<Throws>(); } }");
            AssertCompiles(r);

            var assembly = Load(r.Output);
            InvokeInitialize(assembly);
            var registered = Registered(assembly);
            var aType = assembly.GetType("A");
            var a = Activator.CreateInstance(aType);

            var built = registered[assembly.GetType("Built")].Construct(new[] { a });
            Assert.That(built.GetType().GetField("Dep").GetValue(built), Is.SameAs(a));
            Assert.That(registered[assembly.GetType("Built")].Parameters, Is.EqualTo(new[] { aType }));

            var thrown = assembly.GetType("Throws").GetField("Thrown").GetValue(null);
            var ex = Assert.Throws<TargetInvocationException>(() => registered[assembly.GetType("Throws")].Construct(new[] { a }));
            Assert.That(ex.InnerException, Is.SameAs(thrown));

            // An argument of the wrong type is not the constructor's exception: it is not wrapped.
            Assert.Throws<InvalidCastException>(() => registered[assembly.GetType("Built")].Construct(new object[] { "not an A" }));
        }

        [Test]
        public void Reset_ClearsEveryCall_AndInitializeRegistersThemAgain()
        {
            var r = Run(@"
using Strada.Core.DI;
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }");
            AssertCompiles(r);
            var assembly = Load(r.Output);
            InvokeInitialize(assembly);
            Assert.That(Registered(assembly), Has.Count.EqualTo(1));
            Generated(assembly).GetMethod("Reset", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);
            Assert.That(Registered(assembly), Is.Empty);
            InvokeInitialize(assembly);
            Assert.That(Registered(assembly), Has.Count.EqualTo(1));
        }

        static Assembly Load(CSharpCompilation compilation)
        {
            using var stream = new MemoryStream();
            var emit = compilation.Emit(stream);
            Assert.That(emit.Success, Is.True, string.Join("\n", emit.Diagnostics));
            stream.Position = 0;
            var context = new AssemblyLoadContext(Guid.NewGuid().ToString(), isCollectible: true);
            context.LoadFromStream(new MemoryStream(StubImage()));
            return context.LoadFromStream(stream);
        }

        static Type Generated(Assembly assembly) =>
            assembly.GetTypes().Single(t => t.Namespace != null && t.Namespace.StartsWith("StradaGeneratedConstructors_", StringComparison.Ordinal));

        static void InvokeInitialize(Assembly assembly) =>
            Generated(assembly).GetMethod("Initialize", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, null);

        static Dictionary<Type, (Func<object[], object> Construct, Type[] Parameters)> Registered(Assembly assembly) =>
            (Dictionary<Type, (Func<object[], object>, Type[])>)AssemblyLoadContext.GetLoadContext(assembly).Assemblies
                .Single(a => a.GetName().Name == "Strada.Core").GetType("Strada.Core.DI.GeneratedConstructors").GetField("Registered").GetValue(null);

        [Test]
        public void TheGeneratedClassName_DependsOnTheAssembly_SoTwoAssembliesNeverClash()
        {
            const string source = @"
using Strada.Core.DI;
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }";
            var one = Run(source, assemblyName: "One");
            var two = Run(source, assemblyName: "Two");
            string ClassName(Result x) => x.Generated.Split('\n').Single(l => l.StartsWith("namespace ")).Trim();
            Assert.That(ClassName(one), Is.Not.EqualTo(ClassName(two)));
        }

        // ---- skipped: each would not compile, or might not be the container's call ----------

        static void AssertSkipped(string source, string type)
        {
            var r = Run(source);
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("typeof(" + type + ")"), "no call may be emitted for " + type + ":\n" + r.Generated);
        }

        [Test]
        public void AbstractType_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public abstract class Shape { public Shape() { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Shape>(); } }", "global::Shape");

        [Test]
        public void InterfaceAsTheImplementation_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public interface IShape { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<IShape>(); } }", "global::IShape");

        [Test]
        public void PrivateNestedType_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Owner { private class Hidden { } public static void Configure(ContainerBuilder b) { b.Register<Hidden>(); } }", "global::Owner.Hidden");

        [Test]
        public void ProtectedNestedType_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Owner { protected class Hidden { } public static void Configure(ContainerBuilder b) { b.Register<Hidden>(); } }", "global::Owner.Hidden");

        [Test]
        public void PublicTypeInsideAPrivateOne_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Owner { private class Mid { public class Leaf { } } public static void Configure(ContainerBuilder b) { b.Register<Mid.Leaf>(); } }", "global::Owner.Mid.Leaf");

        // A parameter type the generated class cannot name is refused too (the check is on every
        // parameter), but C#'s consistency rules (CS0051) leave no source that reaches it: a
        // public constructor of a type this assembly can name only takes types it can name. The
        // cross-assembly cases below are where accessibility actually varies.

        [Test]
        public void OpenGeneric_InsideAGenericMethod_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Repo<T> { }
public static class Setup { public static void Configure<T>(ContainerBuilder b) where T : class { b.Register<T>(); b.Register<Repo<T>>(); } }", "T");

        [Test]
        public void ClosedGeneric_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Item { }
public class Repo<T> { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Repo<Item>>(); } }", "global::Repo<global::Item>");

        [Test]
        public void TypeNestedInAGeneric_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Box<T> { public class Lid { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Box<int>.Lid>(); } }", "global::Box<int>.Lid");

        [Test]
        public void OnlyAValueTypeConstructor_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Counter { public Counter(int start) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Counter>(); } }", "global::Counter");

        [Test]
        public void OnlyAByRefConstructor_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class A { }
public class Refs { public Refs(in A a) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Refs>(); } }", "global::Refs");

        [Test]
        public void NoPublicConstructor_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Closed { internal Closed() { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Closed>(); } }", "global::Closed");

        [Test]
        public void DynamicParameter_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Dyn { public Dyn(dynamic d) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Dyn>(); } }", "global::Dyn");

        [Test]
        public void DynamicOrPointerInsideAParameterType_IsSkipped()
        {
            // typeof(IEnumerable<dynamic>) and typeof(int*[]) do not compile (CS1962, CS0214), so
            // the check must look inside arrays and type arguments, not only at the parameter.
            var r = Run(@"
using Strada.Core.DI;
using System.Collections.Generic;
public class DynList { public DynList(IEnumerable<dynamic> items) { } }
public unsafe class PtrArray { public PtrArray(int*[] pointers) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<DynList>(); b.Register<PtrArray>(); } }", unsafeCode: true);
            AssertCompiles(r);
            Assert.That(r.Generated, Is.Empty, r.Generated);
        }

        [Test]
        public void ObsoleteTypeConstructorOrParameter_IsSkipped()
        {
            var r = Run(@"
using Strada.Core.DI;
#pragma warning disable CS0612, CS0618
[System.Obsolete(""gone"", true)] public class Gone { }
public class OldCtor { [System.Obsolete(""gone"", true)] public OldCtor() { } }
[System.Obsolete] public class Dated { }
public class TakesDated { public TakesDated(Dated d) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<OldCtor>(); b.Register<TakesDated>(); b.Register<Dated>(); } }");
            AssertCompiles(r);
            Assert.That(r.Generated, Is.Empty, r.Generated);
        }

        [Test]
        public void VarargConstructor_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public class Varargs { public Varargs(__arglist) { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Varargs>(); } }", "global::Varargs");

        [Test]
        public void SpecialType_IsSkipped() => AssertSkipped(@"
using Strada.Core.DI;
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<string>(); b.Register<object>(); } }", "string");

        [Test]
        public void ARegisterMethodOnAnotherType_IsIgnored() => AssertSkipped(@"
public class A { }
public class MyBuilder { public MyBuilder Register<T>() => this; }
public static class Setup { public static void Configure(MyBuilder b) { b.Register<A>(); } }", "global::A");

        [Test]
        public void NonTypeRegistrations_AreIgnored() => AssertSkipped(@"
using Strada.Core.DI;
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.RegisterFactory<A>(_ => new A()); b.RegisterInstance<A>(new A()); } }", "global::A");

        // ---- types from other assemblies ---------------------------------------------------

        static MetadataReference Library(string source, string name, IEnumerable<MetadataReference> extra = null) =>
            MetadataReference.CreateFromImage(Image(source, name, extra));

        static byte[] Image(string source, string name, IEnumerable<MetadataReference> extra = null)
        {
            var lib = CSharpCompilation.Create(name, new[] { CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest)) },
                BclReferences().Concat(extra ?? Enumerable.Empty<MetadataReference>()),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var stream = new MemoryStream();
            var emit = lib.Emit(stream);
            Assert.That(emit.Success, Is.True, string.Join("\n", emit.Diagnostics));
            return stream.ToArray();
        }

        [Test]
        public void APublicTypeFromAnotherAssembly_IsEmitted_AndCompiles()
        {
            var lib = Library("namespace Lib { public class Dep { } public class Thing { public Thing(Dep d) { } } }", "Lib");
            var r = Run(@"
using Strada.Core.DI;
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Lib.Thing>(); } }", new[] { lib });
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Lib.Thing"), Is.EqualTo(new[] { "global::Lib.Dep" }));
        }

        [Test]
        public void AnotherAssemblysTypeWhoseConstructorTakesAnInternalType_IsSkipped()
        {
            // Lib's internal type is visible to this assembly only through InternalsVisibleTo
            // given to a different name, so the public constructor that takes it cannot be called.
            var lib = Library(@"
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(""Lib.Friend"")]
namespace Lib
{
    internal class Secret { }
    public class Thing { public Thing() { } internal Thing(Secret s) { } }
    public class Odd { internal Odd(Secret s) { } }
}", "Lib");
            var r = Run(@"
using Strada.Core.DI;
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Lib.Thing>(); b.Register<Lib.Odd>(); } }", new[] { lib });
            Assert.That(RegisteredParameters(r, "global::Lib.Thing"), Is.Empty, "only Thing's public constructor counts");
            Assert.That(r.Generated, Does.Not.Contain("Lib.Odd"));
            Assert.That(r.Errors.Where(e => e.Location.SourceTree?.FilePath.Contains("Strada.Generated.Constructors") == true), Is.Empty);
        }

        [Test]
        public void AnInternalTypeFromAFriendAssembly_IsEmitted_AndCompiles()
        {
            var lib = Library(@"
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(""GeneratorHost"")]
namespace Lib { internal class Dep { } internal class Thing { public Thing(Dep d) { } } }", "Lib");
            var r = Run(@"
using Strada.Core.DI;
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Lib.Thing>(); } }", new[] { lib });
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::Lib.Thing"), Is.EqualTo(new[] { "global::Lib.Dep" }));
        }

        // ---- names that must bind to the intended symbol in the generated file (review r1 #1) ---

        [Test]
        public void ADependencyTypeDefinedTwiceAcrossReferences_IsSkipped()
        {
            var a = Library("namespace Lib { public class Dep { } public class Service { public Service(Dep d) { } } }", "LibA");
            var b = Library("namespace Lib { public class Dep { } }", "LibB");
            var r = Run(@"
using Strada.Core.DI;
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Lib.Service>(); } }", new[] { a, b });
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("Lib.Service"), "global::Lib.Dep is ambiguous in the generated file:\n" + r.Generated);
        }

        [Test]
        public void AConsumerTypeShadowingTheDependency_IsSkipped()
        {
            var lib = Library("namespace Lib { public class Dep { } public class Service { public Service(Dep d) { } } }", "Lib");
            var r = Run(@"
using Strada.Core.DI;
namespace Lib { public class Dep { } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Lib.Service>(); } }", new[] { lib });
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("Lib.Service"), "global::Lib.Dep names the consumer's own type there:\n" + r.Generated);
        }

        [Test]
        public void ATypeReachableOnlyThroughAnExternAlias_IsSkipped()
        {
            var lib = Library("namespace Lib { public class Thing { } }", "Lib").WithAliases(new[] { "LibAlias" });
            var r = Run(@"
extern alias LibAlias;
using Strada.Core.DI;
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<LibAlias::Lib.Thing>(); } }", new[] { lib });
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("Lib.Thing"), r.Generated);
        }

        [Test]
        public void AConsumerClassNamedStradaGenerated_DoesNotCollide()
        {
            var r = Run(@"
using Strada.Core.DI;
namespace Strada { public class Generated { } }
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }");
            AssertCompiles(r);
            Assert.That(Registration(r, "global::A"), Is.Not.Null, r.Generated);
        }

        // (A global class Strada already breaks the consumer's own `using Strada.Core.DI`.)
        [TestCase("System")]
        [TestCase("UnityEngine")]
        public void AGlobalTypeHidingANamespaceTheFileNames_LeavesTheFileUncompromised(string name)
        {
            // The stubs come from a reference here: their own source names System.
            var r = Run(@"
using Strada.Core.DI;
public class " + name + @" { }
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }");
            AssertCompiles(r);
        }

        [TestCase("namespace System { public class Exception { } }")]
        [TestCase("namespace System.Reflection { public class TargetInvocationException { } }")]
        public void AConsumerTypeShadowingANameTheFileUses_LeavesTheFileUncompromised(string shadow)
        {
            var r = Run(shadow + @"
namespace Consumer
{
    using Strada.Core.DI;
    public class A { }
    public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }
}");
            AssertCompiles(r);
        }

        // Review r2 #1: each fixed name against the assembly that defines it, not whatever
        // GetTypeByMetadataName returns (the consumer's own type, when it declares one).
        [TestCase("namespace System { public class Type { } }")]
        [TestCase("namespace Strada.Core.DI { public class GeneratedConstructors { } }")]
        [TestCase("namespace UnityEngine { public class RuntimeInitializeOnLoadMethodAttribute { } }")]
        [TestCase("namespace UnityEngine { public class RuntimeInitializeOnLoadMethod : System.Attribute { } }")]
        [TestCase("namespace UnityEngine { public enum RuntimeInitializeLoadType { Other } }")]
        public void AConsumerTypeShadowingAFrameworkTypeTheFileUses_LeavesTheFileUncompromised(string shadow)
        {
            var r = Run(shadow + @"
namespace Consumer
{
    using Strada.Core.DI;
    public class A { }
    public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }
}", new[] { UnityCoreModule() });
            AssertCompiles(r);
        }

        [Test]
        public void WithUnitysCoreModule_TheInitializerRunsOnLoad_UnderTheAttributesFullName()
        {
            var r = Run(@"
using Strada.Core.DI;
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }", new[] { UnityCoreModule() });
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Contain("[global::UnityEngine.RuntimeInitializeOnLoadMethodAttribute(global::UnityEngine.RuntimeInitializeLoadType.SubsystemRegistration)]"));
            Assert.That(Registration(r, "global::A"), Is.Not.Null);
        }

        [Test]
        public void AnInitializerAttributeNotFromUnitysCoreModule_IsNotUsed()
        {
            // No CoreModule referenced: the consumer's look-alike is not Unity's, so the file has
            // no attribute (and still compiles).
            var r = Run(@"
namespace UnityEngine
{
    public enum RuntimeInitializeLoadType { SubsystemRegistration }
    public class RuntimeInitializeOnLoadMethodAttribute : System.Attribute { public RuntimeInitializeOnLoadMethodAttribute(RuntimeInitializeLoadType t) { throw null; } }
}
namespace Consumer
{
    using Strada.Core.DI;
    public class A { }
    public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }
}");
            AssertCompiles(r);
            Assert.That(Registration(r, "global::Consumer.A"), Is.Not.Null, "the calls are still emitted:\n" + r.Generated);
            Assert.That(r.Generated, Does.Not.Contain("RuntimeInitializeOnLoadMethod"));
        }

        // Review r2 #2: another generator may add a part that makes the type abstract or adds
        // required members, to the type or to a base class: a partial type, or one with a partial
        // base class in source, is skipped.
        [Test]
        public void APartialType_OrOneWithAPartialBaseClass_IsSkipped()
        {
            var lib = Library("namespace Lib { public class MetadataBase { } }", "Lib");
            var r = Run(@"
using Strada.Core.DI;
public partial class WithCtor { public WithCtor() { } }
public partial class PartialBase { }
public class Derived : PartialBase { }
public class Deeper : Derived { }
public class PlainBase { }
public class OnPlain : PlainBase { }
public class OnMetadata : Lib.MetadataBase { }
public static class Setup { public static void Configure(ContainerBuilder b)
{ b.Register<WithCtor>(); b.Register<Derived>(); b.Register<Deeper>(); b.Register<OnPlain>(); b.Register<OnMetadata>(); } }", new[] { lib });
            AssertCompiles(r);
            foreach (var skipped in new[] { "WithCtor", "Derived", "Deeper" })
                Assert.That(Registration(r, "global::" + skipped), Is.Null, skipped + ":\n" + r.Generated);
            Assert.That(Registration(r, "global::OnPlain"), Is.Not.Null);
            Assert.That(Registration(r, "global::OnMetadata"), Is.Not.Null);
        }

        // Review r2 #3: [Experimental] makes a use a compiler error (Roslyn 4.8+).
        [Test]
        public void ExperimentalConstructorsTypesParametersAndBases_AreSkipped_FromSourceOrMetadata()
        {
            var lib = Library(@"
using System.Diagnostics.CodeAnalysis;
namespace Lib
{
    public class Ctor { [Experimental(""STRADADEMO"")] public Ctor() { } }
    [Experimental(""STRADADEMO"")] public class Dep { }
    public class Plain { }
}", "Lib");
            var r = Run(@"
#pragma warning disable STRADADEMO
using System.Diagnostics.CodeAnalysis;
using Strada.Core.DI;
public class SourceCtor { [Experimental(""STRADADEMO"")] public SourceCtor() { } }
[Experimental(""STRADADEMO"")] public class SourceType { }
[Experimental(""STRADADEMO"")] public class SourceBase { }
public class OnSourceBase : SourceBase { }
public class TakesDep { public TakesDep(Lib.Dep d) { } }
public class TakesListOfDep { public TakesListOfDep(System.Collections.Generic.List<Lib.Dep> d) { } }
public class Fine { }
public static class Setup { public static void Configure(ContainerBuilder b)
{
    b.Register<SourceCtor>(); b.Register<SourceType>(); b.Register<OnSourceBase>();
    b.Register<Lib.Ctor>(); b.Register<TakesDep>(); b.Register<TakesListOfDep>(); b.Register<Lib.Plain>(); b.Register<Fine>();
} }", new[] { lib });
            AssertCompiles(r);
            foreach (var skipped in new[] { "global::SourceCtor", "global::SourceType", "global::OnSourceBase", "global::Lib.Ctor", "global::TakesDep", "global::TakesListOfDep" })
                Assert.That(Registration(r, skipped), Is.Null, skipped + ":\n" + r.Generated);
            Assert.That(Registration(r, "global::Lib.Plain"), Is.Not.Null);
            Assert.That(Registration(r, "global::Fine"), Is.Not.Null);
        }

        [Test]
        public void AGeneratedNamespaceAlreadyTaken_EmitsNothing()
        {
            // The class's namespace is derived from the assembly name; a type or namespace of the
            // same name already in the compilation would collide with it.
            var probe = Run(@"
using Strada.Core.DI;
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }");
            var ns = probe.Generated.Split('\n').Single(l => l.StartsWith("namespace ")).Substring("namespace ".Length).Trim();
            var r = Run(@"
using Strada.Core.DI;
namespace " + ns + @" { public class Taken { } }
public class A { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<A>(); } }");
            AssertCompiles(r);
            Assert.That(r.Generated, Is.Empty, r.Generated);
        }

        // ---- locals are explicitly typed (review r1 #2) ---------------------------------------

        [Test]
        public void AConsumerTypeNamedVar_DoesNotChangeWhichConstructorTheCallReaches()
        {
            // With `var`, the local's type is the user's @var, and the implicit conversion makes
            // `new S(p0)` reach S(@var) while the container (and reflection) call S(string).
            var r = Run(@"
using Strada.Core.DI;
public class @var { public static implicit operator @var(string s) => new @var(); public static implicit operator string(@var v) => throw new System.InvalidOperationException(); }
public class S { public string Chosen; public S(string s) { Chosen = ""string""; } public S(@var v) { Chosen = ""var""; } }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<S>(); } }");
            AssertCompiles(r);
            Assert.That(RegisteredParameters(r, "global::S"), Is.EqualTo(new[] { "string" }));
            var assembly = Load(r.Output);
            InvokeInitialize(assembly);
            var built = Registered(assembly)[assembly.GetType("S")].Construct(new object[] { "x" });
            Assert.That(built.GetType().GetField("Chosen").GetValue(built), Is.EqualTo("string"));
        }

        // ---- constructors another generator could remove (review r1 #3) ------------------------

        [Test]
        public void APartialType_IsSkipped_WithAnImplicitConstructorOrAnExplicitOne()
        {
            // Round 1 skipped only the implicit constructor; round 2 (another generator may make
            // the type abstract or add a required member) skips every partial type.
            var r = Run(@"
using Strada.Core.DI;
public partial class Implicit { }
public partial class Explicit { public Explicit() { } }
public class Plain { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Implicit>(); b.Register<Explicit>(); b.Register<Plain>(); } }");
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("global::Implicit"), r.Generated);
            Assert.That(Registration(r, "global::Explicit"), Is.Null, r.Generated);
            Assert.That(Registration(r, "global::Plain"), Is.Not.Null, r.Generated);
        }

        // ---- C# 11 shapes a plain `new` cannot build (review r1 #4) ----------------------------

        [Test]
        public void RequiredMembers_DeclaredOrInherited_AreSkipped()
        {
            var r = Run(@"
using Strada.Core.DI;
public class Named { public required string Name { get; init; } }
public class Derived : Named { }
public class Plain { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Named>(); b.Register<Derived>(); b.Register<Plain>(); } }",
                language: LanguageVersion.CSharp11);
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("global::Named"), r.Generated);
            Assert.That(r.Generated, Does.Not.Contain("global::Derived"), r.Generated);
            Assert.That(Registration(r, "global::Plain"), Is.Not.Null, "the check must not refuse everything");
        }

        [Test]
        public void RequiredMembersFromAReferencedAssembly_AreSkipped()
        {
            var lib = Library(@"
namespace Lib
{
    public class Named { public required string Name { get; init; } }
    public class Derived : Named { }
}", "Lib");
            var r = Run(@"
using Strada.Core.DI;
public class Local : Lib.Derived { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Lib.Derived>(); b.Register<Local>(); } }",
                new[] { lib }, language: LanguageVersion.CSharp11);
            AssertCompiles(r);
            Assert.That(r.Generated, Is.Empty, r.Generated);
        }

        [Test]
        public void AFileLocalType_IsSkipped()
        {
            var r = Run(@"
using Strada.Core.DI;
file class Local { }
public class Plain { }
public static class Setup { public static void Configure(ContainerBuilder b) { b.Register<Local>(); b.Register<Plain>(); } }",
                language: LanguageVersion.CSharp11);
            AssertCompiles(r);
            Assert.That(r.Generated, Does.Not.Contain("Local"), r.Generated);
            Assert.That(Registration(r, "global::Plain"), Is.Not.Null);
        }

        [Test]
        public void ModuleRegisterFactoryOfTwoTypes_IsRecognised_TheDelegateOverloadIsNot()
        {
            var r = Run(@"
using Strada.Core.Modules;
public interface IA { } public class A : IA { }
public class B { }
public static class Setup { public static void Configure(IModuleBuilder m) { m.RegisterFactory<IA, A>(); m.RegisterFactory<B>(_ => new B()); } }");
            AssertCompiles(r);
            Assert.That(Registration(r, "global::A"), Is.Not.Null, r.Generated);
            Assert.That(r.Generated, Does.Not.Contain("global::B"), r.Generated);
        }

        // ---- against the real package ------------------------------------------------------

        [Test]
        public void AgainstTheRealPackage_TheGeneratedFileCompiles()
        {
            var references = FrameworkReferences.Require();
            var compilation = CSharpCompilation.Create(
                "GeneratedModule",
                new[] { CSharpSyntaxTree.ParseText(@"
using Strada.Core.DI;
using Strada.Core.Modules;
namespace Game
{
    public interface IWallet { }
    public class Wallet : IWallet { }
    public class Shop { public Shop(IWallet wallet, IContainer container) { } }
    public class Panel { }
    public static class Setup
    {
        public static void Configure(ContainerBuilder b, IModuleBuilder m)
        {
            b.Register<IWallet, Wallet>();
            b.Register<Shop>(Lifetime.Transient);
            m.RegisterController<Panel>();
            using var c = b.Build();
            c.CreateScope(s => s.Register<Panel>()).Dispose();
        }
    }
}", new CSharpParseOptions(LanguageVersion.CSharp9)) },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            if (compilation.GetTypeByMetadataName("Strada.Core.DI.GeneratedConstructors") == null)
                FrameworkReferences.Missing("the host project's Strada.Core.dll predates GeneratedConstructors; recompile it from this checkout.");

            CSharpGeneratorDriver.Create(new ISourceGenerator[] { new RegistrationConstructorGenerator().AsSourceGenerator() }, parseOptions: new CSharpParseOptions(LanguageVersion.CSharp9))
                .RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);
            var generated = string.Join("\n", output.SyntaxTrees.Skip(1).Select(t => t.ToString()));
            var errors = output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

            Assert.That(errors.Select(e => e.ToString()), Is.Empty, generated);
            Assert.That(generated, Does.Contain("[global::UnityEngine.RuntimeInitializeOnLoadMethodAttribute("));
            foreach (var type in new[] { "Wallet", "Shop", "Panel" })
                Assert.That(generated, Does.Contain("typeof(global::Game." + type + ")"), type);
            Assert.That(generated, Does.Contain("typeof(global::Game.Shop), New1, typeof(global::Game.IWallet), typeof(global::Strada.Core.DI.IContainer)"));
        }
    }
}
