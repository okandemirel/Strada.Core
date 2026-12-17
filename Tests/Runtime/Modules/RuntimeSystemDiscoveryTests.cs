using System;
using System.Linq;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.Modules;

namespace Strada.Core.Tests.Tests.Runtime.Modules
{
    /// <summary>
    /// M10-59: an open generic system was offered, though it cannot be instantiated.
    /// M10-82: the "System" prefix also skipped an application assembly such as Systems.Combat.
    /// M10-107: DiscoverSystems() returned a lazy view of the live cache, which a Refresh
    /// changed under an enumeration in progress.
    /// </summary>
    [TestFixture]
    public sealed class RuntimeSystemDiscoveryTests
    {
        public class OpenGenericDiscoverySystem<T> : ISystem
        {
            public void Initialize() { }
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        public sealed class ClosedDiscoverySystem : OpenGenericDiscoverySystem<int> { }

        private sealed class NamedAssembly : Assembly
        {
            private readonly string _name;
            public NamedAssembly(string name) => _name = name;
            public override AssemblyName GetName() => new AssemblyName(_name);
            public override bool IsDynamic => false;
        }

        private static bool Skipped(string assemblyName) =>
            (bool)typeof(RuntimeSystemDiscovery)
                .GetMethod("ShouldSkipAssembly", BindingFlags.NonPublic | BindingFlags.Static)
                .Invoke(null, new object[] { new NamedAssembly(assemblyName) });

        [Test]
        public void AnOpenGenericSystem_IsNotOffered_ItsClosedSubclassIs()
        {
            var found = RuntimeSystemDiscovery.DiscoverSystemsInAssembly(typeof(RuntimeSystemDiscoveryTests).Assembly)
                .Select(s => s.Type).ToList();

            Assert.That(found, Has.No.Member(typeof(OpenGenericDiscoverySystem<>)));
            Assert.That(found, Has.Member(typeof(ClosedDiscoverySystem)));
            Assert.That(found.Where(t => t.ContainsGenericParameters), Is.Empty);
        }

        [TestCase("System", true)]
        [TestCase("System.Core", true)]
        [TestCase("Microsoft.CSharp", true)]
        [TestCase("mscorlib", true)]
        [TestCase("UnityEngine.CoreModule", true)]
        [TestCase("Systems.Combat", false)]
        [TestCase("SystemShock.Gameplay", false)]
        [TestCase("MicrosoftFlightGame", false)]
        public void OnlyFrameworkAssemblies_AreSkipped(string name, bool skipped)
        {
            Assert.That(Skipped(name), Is.EqualTo(skipped));
        }

        [Test]
        public void ARefresh_DuringAnEnumeration_DoesNotBreakIt()
        {
            RuntimeSystemDiscovery.Refresh();
            var all = RuntimeSystemDiscovery.DiscoverSystems();
            int expected = all.Count();
            Assume.That(expected, Is.GreaterThan(1));

            int seen = 0;
            Assert.DoesNotThrow(() =>
            {
                foreach (var _ in all)
                {
                    if (seen++ == 0) RuntimeSystemDiscovery.Refresh();
                }
            });
            Assert.That(seen, Is.EqualTo(expected), "the result is the set discovered when it was asked for");
        }
    }
}
