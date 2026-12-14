using System;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Strada.SourceGeneration;

namespace Strada.Core.DotnetTests.Generators
{
    /// <summary>
    /// M02-07: the ECS builds its job wrappers inside generic methods, where Burst's AOT
    /// discovery cannot see the closed types, so a job nobody registered by hand ran as managed
    /// code in an IL2CPP player. The generator registers every wrapper an IJobComponent struct
    /// needs, and only when the compilation can name the attribute.
    /// </summary>
    [TestFixture]
    public class JobRegistrationGeneratorTests
    {
        // Stand-ins for Unity.Jobs and Strada.Core.ECS.Jobs, shaped like the real ones.
        const string Unity = @"
namespace Unity.Jobs
{
    [System.AttributeUsage(System.AttributeTargets.Assembly, AllowMultiple = true)]
    public sealed class RegisterGenericJobTypeAttribute : System.Attribute { public RegisterGenericJobTypeAttribute(System.Type type) { } }
}";

        const string Burst = @"
namespace Unity.Burst
{
    [System.AttributeUsage(System.AttributeTargets.Struct | System.AttributeTargets.Method | System.AttributeTargets.Class)]
    public sealed class BurstCompileAttribute : System.Attribute { }
}";

        const string Strada = @"
namespace Strada.Core.ECS { public interface IComponent { } }
namespace Strada.Core.ECS.Jobs
{
    using Strada.Core.ECS;
    public interface IJobComponent<T1> where T1 : unmanaged, IComponent { void Execute(int e, ref T1 a); }
    public interface IJobComponent<T1, T2> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent { void Execute(int e, ref T1 a, ref T2 b); }
    public interface IJobComponent<T1, T2, T3> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent where T3 : unmanaged, IComponent { void Execute(int e, ref T1 a, ref T2 b, ref T3 c); }
    public interface IJobComponent<T1, T2, T3, T4> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent where T3 : unmanaged, IComponent where T4 : unmanaged, IComponent { void Execute(int e, ref T1 a, ref T2 b, ref T3 c, ref T4 d); }
    public struct ComponentJobParallel<TJob, T1> where TJob : struct, IJobComponent<T1> where T1 : unmanaged, IComponent { }
    public struct ComponentJobParallel<TJob, T1, T2> where TJob : struct, IJobComponent<T1, T2> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent { }
    public struct ComponentJobParallelAligned<TJob, T1, T2> where TJob : struct, IJobComponent<T1, T2> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent { }
    public struct ComponentJobParallel<TJob, T1, T2, T3> where TJob : struct, IJobComponent<T1, T2, T3> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent where T3 : unmanaged, IComponent { }
    public struct ComponentJobParallel<TJob, T1, T2, T3, T4> where TJob : struct, IJobComponent<T1, T2, T3, T4> where T1 : unmanaged, IComponent where T2 : unmanaged, IComponent where T3 : unmanaged, IComponent where T4 : unmanaged, IComponent { }
}";

        const string Jobs = @"
using Strada.Core.ECS;
using Strada.Core.ECS.Jobs;
namespace Game
{
    public struct Pos : IComponent { public float X; }
    public struct Vel : IComponent { public float X; }
    public struct Hp : IComponent { public int V; }
    public struct Tag : IComponent { }
    [Unity.Burst.BurstCompile] public struct Move : IJobComponent<Pos, Vel> { public void Execute(int e, ref Pos p, ref Vel v) => p.X += v.X; }
    [Unity.Burst.BurstCompile] internal struct Heal : IJobComponent<Hp> { public void Execute(int e, ref Hp h) => h.V++; }
    [Unity.Burst.BurstCompile] public struct Three : IJobComponent<Pos, Vel, Hp> { public void Execute(int e, ref Pos p, ref Vel v, ref Hp h) { } }
    [Unity.Burst.BurstCompile] public struct Four : IJobComponent<Pos, Vel, Hp, Tag> { public void Execute(int e, ref Pos p, ref Vel v, ref Hp h, ref Tag t) { } }
    public class Outer
    {
        [Unity.Burst.BurstCompile] public struct Nested : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
        [Unity.Burst.BurstCompile] private struct Hidden : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
    }
    [Unity.Burst.BurstCompile] public struct Open<T> : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
    // No [BurstCompile]: its author never meant it for Burst.
    public struct NotBurst : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
}";

        static (string generated, string[] errors) Run(params string[] sources)
        {
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Where(p => Path.GetFileName(p).StartsWith("System.", StringComparison.Ordinal) || Path.GetFileName(p) == "mscorlib.dll" || Path.GetFileName(p) == "netstandard.dll")
                .Select(p => MetadataReference.CreateFromFile(p))
                .ToList();

            var compilation = CSharpCompilation.Create(
                "GameJobs",
                sources.Select(s => CSharpSyntaxTree.ParseText(s)),
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

            var driver = CSharpGeneratorDriver.Create(new JobRegistrationGenerator());
            driver.RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

            var generated = string.Join("\n", output.SyntaxTrees.Skip(sources.Length).Select(t => t.ToString()));
            var errors = generatorDiagnostics.Concat(output.GetDiagnostics())
                .Where(d => d.Severity == DiagnosticSeverity.Error)
                .Select(d => d.ToString())
                .ToArray();
            return (generated, errors);
        }

        static string Registered(string wrapper) => $"[assembly: global::Unity.Jobs.RegisterGenericJobType(typeof({wrapper}))]";

        [Test]
        public void EveryWrapperShape_IsRegistered_AndTheOutputCompiles()
        {
            var (generated, errors) = Run(Unity, Burst, Strada, Jobs);

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(generated, Does.Contain(Registered("global::Strada.Core.ECS.Jobs.ComponentJobParallel<global::Game.Move, global::Game.Pos, global::Game.Vel>")));
            Assert.That(generated, Does.Contain(Registered("global::Strada.Core.ECS.Jobs.ComponentJobParallelAligned<global::Game.Move, global::Game.Pos, global::Game.Vel>")));
            Assert.That(generated, Does.Contain(Registered("global::Strada.Core.ECS.Jobs.ComponentJobParallel<global::Game.Heal, global::Game.Hp>")));
            Assert.That(generated, Does.Contain(Registered("global::Strada.Core.ECS.Jobs.ComponentJobParallel<global::Game.Three, global::Game.Pos, global::Game.Vel, global::Game.Hp>")));
            Assert.That(generated, Does.Contain(Registered("global::Strada.Core.ECS.Jobs.ComponentJobParallel<global::Game.Four, global::Game.Pos, global::Game.Vel, global::Game.Hp, global::Game.Tag>")));
            Assert.That(generated, Does.Contain(Registered("global::Strada.Core.ECS.Jobs.ComponentJobParallel<global::Game.Outer.Nested, global::Game.Hp>")));
            // One aligned registration only: the other arities have no aligned wrapper.
            Assert.That(generated.Split("ComponentJobParallelAligned").Length - 1, Is.EqualTo(1));
        }

        [Test]
        public void PrivateNestedAndOpenJobs_AreSkipped_NotAnError()
        {
            var (generated, errors) = Run(Unity, Burst, Strada, Jobs);

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(generated, Does.Not.Contain("Hidden"), "typeof() of a private nested type at assembly scope is CS0122");
            Assert.That(generated, Does.Not.Contain("Open"), "an open generic job has no closed wrapper to register");
        }

        // Jobs that compile but that an assembly-level typeof() cannot name without an error:
        // a file-local struct (CS0234 from another file) and anything obsolete as an error
        // (CS0619), the job itself or a type that contains it.
        const string Unnameable = @"
using System;
using Strada.Core.ECS;
using Strada.Core.ECS.Jobs;
namespace Game
{
    [Unity.Burst.BurstCompile] file struct FileLocal : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
    [Unity.Burst.BurstCompile, Obsolete(""removed"", true)] public struct Gone : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
    [Obsolete(""removed"", true)] public class GoneOuter
    {
        public struct GoneComponent : IComponent { }
        [Unity.Burst.BurstCompile] public struct Inner : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
        [Unity.Burst.BurstCompile] public struct UsesGone : IJobComponent<GoneComponent> { public void Execute(int e, ref GoneComponent c) { } }
    }
    // Codex round 2: the error-obsolete type is an argument of a CONTAINING type.
    [Obsolete(""gone"", true)] public struct Old { }
    public class Group<T> { public struct Data : IComponent { } }
    [Unity.Burst.BurstCompile, Obsolete(""deprecated"")] public struct MovesGroupData : IJobComponent<Group<Old>.Data> { public void Execute(int e, ref Group<Old>.Data p) { } }
    [Obsolete(""old, still usable"")] [Unity.Burst.BurstCompile] public struct Deprecated : IJobComponent<Hp> { public void Execute(int e, ref Hp h) { } }
}";

        [Test]
        public void FileLocalAndErrorObsoleteJobs_AreSkipped_AndTheOutputCompiles()
        {
            var (generated, errors) = Run(Unity, Burst, Strada, Jobs, Unnameable);

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(generated, Does.Not.Contain("FileLocal"));
            Assert.That(generated, Does.Not.Contain("Gone"));
            Assert.That(generated, Does.Not.Contain("MovesGroupData"), "Group<Old>.Data names an error-obsolete type");
            Assert.That(generated, Does.Contain("ComponentJobParallel<global::Game.Deprecated"), "an obsolete-as-warning job is still registered");
            Assert.That(generated, Does.Contain("ComponentJobParallel<global::Game.Heal"), "the rest are still registered");
        }

        [Test]
        public void AJobWithoutBurstCompile_IsNotRegistered()
        {
            // Registration makes Burst AOT compile the job in a player whether or not it is ever
            // scheduled: a job not marked for Burst must not be able to fail a player build.
            var (generated, errors) = Run(Unity, Burst, Strada, Jobs);

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(generated, Does.Not.Contain("NotBurst"));
            Assert.That(generated, Does.Contain("ComponentJobParallel<global::Game.Heal"), "a [BurstCompile] job beside it still is");
        }

        [Test]
        public void WithoutTheUnityAttribute_NothingIsEmitted()
        {
            var (generated, errors) = Run(Burst, Strada, Jobs);

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(generated, Does.Not.Contain("RegisterGenericJobType"));
        }

        [Test]
        public void AWrapperRegisteredByHand_IsNotRegisteredAgain()
        {
            const string byHand = "[assembly: Unity.Jobs.RegisterGenericJobType(typeof(Strada.Core.ECS.Jobs.ComponentJobParallel<Game.Heal, Game.Hp>))]";
            var (generated, errors) = Run(Unity, Burst, Strada, Jobs, byHand);

            Assert.That(errors, Is.Empty, string.Join("\n", errors));
            Assert.That(generated, Does.Not.Contain("ComponentJobParallel<global::Game.Heal"));
            Assert.That(generated, Does.Contain("ComponentJobParallel<global::Game.Move"), "the rest are still registered");
        }
    }
}
