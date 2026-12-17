using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.DI.AutoBinding;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// M01-09 / M08-01: the generated registry was looked up only in Assembly-CSharp(-firstpass).
    /// An asmdef's registry was never used, and once an Assembly-CSharp registry existed every
    /// other assembly was skipped and the include/exclude patterns ignored.
    /// This assembly is an asmdef with [AutoRegister*] types, so the source generator gives it
    /// its own Strada.Generated.StradaGeneratedRegistry.
    /// </summary>
    [TestFixture]
    public class AutoBindingRegistryLookupTests
    {
        private const string RegistryName = "Strada.Generated.StradaGeneratedRegistry";

        /// <summary>Records what is registered instead of building anything.</summary>
        private sealed class RecordingBuilder : IContainerBuilder
        {
            public readonly List<Type> Registered = new List<Type>();
            public readonly List<(Type Service, Type Implementation)> Pairs = new List<(Type, Type)>();

            public IContainerBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Singleton)
                where TInterface : class where TImplementation : class, TInterface
            {
                Registered.Add(typeof(TImplementation));
                Pairs.Add((typeof(TInterface), typeof(TImplementation)));
                return this;
            }

            public IContainerBuilder Register<T>(Lifetime lifetime = Lifetime.Singleton) where T : class
            {
                Registered.Add(typeof(T));
                Pairs.Add((typeof(T), typeof(T)));
                return this;
            }

            public IContainerBuilder RegisterFactory<T>(Func<IContainer, T> factory, Lifetime lifetime = Lifetime.Transient) where T : class => this;
            public IContainerBuilder RegisterInstance<T>(T instance) where T : class => this;
            public IContainerBuilder RegisterInstance(Type serviceType, object instance) => this;
            public IContainer Build() => throw new NotSupportedException();
        }

        private static string ThisAssembly => typeof(AutoBindingRegistryLookupTests).Assembly.GetName().Name;
        private const string FixtureAssembly = "Strada.Core.Tests.AutoBindingFixture";
        private const string UncoveredAssembly = "AutoBindingUncoveredFixture";
        private const string UncoveredRegistryName = RegistryName;

        [SetUp]
        public void SetUp()
        {
            RuntimeAutoBindingScanner.ClearCache();
            Assume.That(typeof(AutoBindingRegistryLookupTests).Assembly.GetType(RegistryName, false), Is.Not.Null,
                "precondition: the source generator ran on this assembly");
        }

        [TearDown]
        public void TearDown() => RuntimeAutoBindingScanner.ClearCache();

        [Test]
        public void AnAsmdefsGeneratedRegistry_IsUsed_InsteadOfAReflectionScan()
        {
            var builder = new RecordingBuilder();

            builder.RegisterAutoBindings(new[] { ThisAssembly }, Array.Empty<string>());

            Assert.That(builder.Registered, Has.Member(typeof(TestAutoRegisteredService)));
            Assert.That(RuntimeAutoBindingScanner.GetCachedCount(), Is.EqualTo(0),
                "the assembly has a generated registry; it must not be scanned by reflection as well");
        }

        [Test]
        public void ExcludePatterns_ApplyToGeneratedRegistries()
        {
            var builder = new RecordingBuilder();

            builder.RegisterAutoBindings(new[] { ThisAssembly }, new[] { ThisAssembly });

            Assert.That(builder.Registered, Has.No.Member(typeof(TestAutoRegisteredService)));
        }

        [Test]
        public void IncludePatterns_ApplyToGeneratedRegistries()
        {
            var builder = new RecordingBuilder();

            builder.RegisterAutoBindings(new[] { "No.Such.Assembly" }, Array.Empty<string>());

            Assert.That(builder.Registered, Has.No.Member(typeof(TestAutoRegisteredService)));
        }

        [Test]
        public void ServiceAttributedAndRecordTypes_InAnAssemblyWithARegistry_AreStillRegistered()
        {
            var builder = new RecordingBuilder();

            builder.RegisterAutoBindings(new[] { ThisAssembly }, Array.Empty<string>());

            Assert.That(builder.Registered, Has.Member(typeof(ServiceAttributedClass)), "[Service] was registered before the registry was used");
            Assert.That(builder.Registered, Has.Member(typeof(AutoRegisteredRecord)), "an attributed record was registered before the registry was used");
            Assert.That(builder.Registered, Has.Member(typeof(TestAutoRegisteredService)));
        }

        [Test]
        public void Priority_DecidesTheWinner_AcrossAssemblies()
        {
            var builder = new RecordingBuilder();

            // AHighPriorityPick (priority 100) lives in this assembly, ZLowPriorityPick (priority 0)
            // in Strada.Core.Tests.AutoBindingFixture. By name alone Z registers last and wins.
            builder.RegisterAutoBindings(new[] { ThisAssembly, FixtureAssembly }, Array.Empty<string>());

            var implementations = new List<string>();
            foreach (var (service, implementation) in builder.Pairs)
                if (service == typeof(ICloneable)) implementations.Add(implementation.FullName);
            Assert.That(implementations, Is.EqualTo(new[] { "Strada.Core.Tests.Tests.Runtime.DI.ZLowPriorityPick", typeof(AHighPriorityPick).FullName }),
                "both assemblies' registrations, the fixture's first: the higher priority registers last and wins");
        }

        [Test]
        public void GetAutoBindingCount_CountsTheLastRegistrationPass_Once()
        {
            var builder = new RecordingBuilder();
            builder.RegisterAutoBindingsRuntime(new[] { ThisAssembly }, Array.Empty<string>());
            var registered = RuntimeAutoBindingScanner.ScanAssemblies(new[] { ThisAssembly }, Array.Empty<string>()).Count;
            Assume.That(registered, Is.GreaterThan(0));
            Assert.That(ContainerBuilderExtensions.GetAutoBindingCount(), Is.EqualTo(registered));

            // A scan that registers nothing replaces the scanner's cache, not the last pass's count.
            RuntimeAutoBindingScanner.ScanAssemblies(new[] { "No.Such.Assembly" }, Array.Empty<string>());

            Assert.That(ContainerBuilderExtensions.GetAutoBindingCount(), Is.EqualTo(registered),
                "the count of the last registration pass, not of whatever the scanner scanned last");
        }

        // B3: a registry that does not cover its assembly must leave that assembly to the scan, even
        // where the scanner's default includes would not reach it (AutoBindingUncoveredFixture).

        [Test]
        public void AnIncompleteRegistry_LeavesItsAssemblyToTheScan()
        {
            Assume.That(Type.GetType(UncoveredRegistryName + ", " + UncoveredAssembly, false)?.GetProperty("CoversAllAttributedTypes")?.GetValue(null),
                Is.EqualTo(false), "precondition: the fixture's registry does not cover it");
            var builder = new RecordingBuilder();

            builder.RegisterAutoBindings();

            var names = new List<string>();
            foreach (var type in builder.Registered) names.Add(type.FullName);
            Assert.That(names, Has.Member("AutoBindingUncoveredFixture.UncoveredPublicService"));
            Assert.That(names, Has.Member("AutoBindingUncoveredFixture.UncoveredOuter+UncoveredHiddenService"),
                "the type the registry could not name");
        }

        [Test]
        public void AnIncompleteRegistry_StillHonoursTheCallersExcludes()
        {
            var builder = new RecordingBuilder();

            builder.RegisterAutoBindings(null, new[] { UncoveredAssembly });

            foreach (var type in builder.Registered)
                Assert.That(type.Assembly.GetName().Name, Is.Not.EqualTo(UncoveredAssembly));
        }

        [Test]
        public void TheGeneratedRegistry_IsPreservedFromManagedCodeStripping()
        {
            var registry = typeof(AutoBindingRegistryLookupTests).Assembly.GetType(RegistryName, false);

            Assert.That(registry.IsDefined(typeof(UnityEngine.Scripting.PreserveAttribute), false), Is.True,
                "IL2CPP strips a type only reached by reflection unless it is preserved");
            Assert.That(registry.GetMethod("RegisterAll").IsDefined(typeof(UnityEngine.Scripting.PreserveAttribute), false), Is.True);
            // What the runtime reads first: stripped, every registry looks absent.
            Assert.That(registry.GetProperty("CoversAllAttributedTypes").IsDefined(typeof(UnityEngine.Scripting.PreserveAttribute), false), Is.True);
            Assert.That(registry.GetProperty("AttributedTypes").IsDefined(typeof(UnityEngine.Scripting.PreserveAttribute), false), Is.True);
        }
    }

    [Strada.Core.DI.Attributes.Service(Lifetime.Singleton)]
    public sealed class ServiceAttributedClass { }

    [Strada.Core.DI.Attributes.AutoRegisterSingleton]
    public sealed record AutoRegisteredRecord;

    [Strada.Core.DI.Attributes.AutoRegisterSingleton(As = typeof(ICloneable), Priority = 100)]
    public sealed class AHighPriorityPick : ICloneable
    {
        public object Clone() => this;
    }
}
