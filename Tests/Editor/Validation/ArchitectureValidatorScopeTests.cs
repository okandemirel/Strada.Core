using NUnit.Framework;
using Strada.Core.Editor.Validation;

namespace Strada.Core.Editor.Tests.Validation
{
    /// <summary>
    /// ED-04: ValidateAll only looked at assemblies whose name starts with "Strada.", so a
    /// game's own Assembly-CSharp and any Game.* assembly that references Strada.Core were
    /// never validated. The rule is now: Strada.*, Assembly-CSharp*, or anything that
    /// references Strada.Core.
    /// </summary>
    [TestFixture]
    public class ArchitectureValidatorScopeTests
    {
        [Test]
        public void StradaAssemblies_AreCandidates()
        {
            Assert.That(ArchitectureValidator.IsCandidateAssembly(typeof(Strada.Core.ECS.World.World).Assembly), Is.True);
            Assert.That(ArchitectureValidator.IsCandidateAssembly(typeof(ArchitectureValidator).Assembly), Is.True);
        }

        [Test]
        public void AnAssemblyThatReferencesStradaCore_IsACandidate()
        {
            // This test assembly references Strada.Core and is not named Strada.Core itself.
            Assert.That(ArchitectureValidator.IsCandidateAssembly(typeof(ArchitectureValidatorScopeTests).Assembly), Is.True);
        }

        [Test]
        public void FrameworkAndEngineAssemblies_AreNot()
        {
            Assert.That(ArchitectureValidator.IsCandidateAssembly(typeof(object).Assembly), Is.False);
            Assert.That(ArchitectureValidator.IsCandidateAssembly(typeof(UnityEngine.Object).Assembly), Is.False);
            Assert.That(ArchitectureValidator.IsCandidateAssembly(typeof(UnityEditor.Editor).Assembly), Is.False);
        }
    }
}
