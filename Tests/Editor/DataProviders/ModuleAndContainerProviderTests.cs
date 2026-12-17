using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.DI.Attributes;
using Strada.Core.Editor.DataProviders;
using Strada.Core.Modules;
using UnityEngine;

namespace Strada.Core.Editor.Tests.DataProviders
{
    /// <summary>
    /// What the Module and Container data providers report against what the bootstrapper and
    /// the container actually do (Faz 14: M05-49, M07-42, M07-43, M07-44, M10-80).
    /// </summary>
    [TestFixture]
    public class ModuleAndContainerProviderTests
    {
        private sealed class TestModule : ModuleConfig
        {
            public static TestModule Make(string name, int priority)
            {
                var module = CreateInstance<TestModule>();
                module.name = name;
                module._moduleName = name;
                module._priority = priority;
                return module;
            }

            public void DependOn(ModuleConfig other) => _dependencies.Add(other);
        }

        private readonly List<Object> _created = new List<Object>();

        private TestModule Module(string name, int priority)
        {
            var module = TestModule.Make(name, priority);
            _created.Add(module);
            return module;
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var o in _created) Object.DestroyImmediate(o);
            _created.Clear();
        }

        // M07-44 / M05-49: the providers listed the raw enabled list, duplicates included,
        // and the Dashboard sorted it by priority only. The bootstrapper deduplicates, sorts
        // by priority and then puts dependencies first.
        [Test]
        public void InitializationOrder_MatchesTheBootstrapper()
        {
            var a = Module("A", 0);
            var b = Module("B", 10);
            var c = Module("C", 5);
            a.DependOn(b);

            var order = ModuleDataProvider.InitializationOrder(new ModuleConfig[] { a, c, b, a });

            Assert.That(order.Select(m => m.ModuleName), Is.EqualTo(new[] { "B", "A", "C" }));
        }

        [Test]
        public void InitializationOrder_WithACycle_FallsBackToPriorityOrder()
        {
            var a = Module("A", 0);
            var b = Module("B", 10);
            a.DependOn(b);
            b.DependOn(a);

            var order = ModuleDataProvider.InitializationOrder(new ModuleConfig[] { b, a, b });

            Assert.That(order.Select(m => m.ModuleName), Is.EqualTo(new[] { "A", "B" }));
        }

        // M07-43: the errors were joined and split after the first ':', so a missing-dependency
        // error listed after the cycle was glued onto the last module of the path.
        [Test]
        public void CyclePath_IsReadFromTheCycleErrorOnly()
        {
            var errors = new List<string>
            {
                "Circular dependency detected: A -> B -> A",
                "Module 'C' depends on 'D' which is not enabled"
            };

            Assert.That(ModuleDataProvider.ParseCyclePath(errors), Is.EqualTo(new[] { "A", "B", "A" }));
            Assert.That(ModuleDataProvider.ParseCyclePath(new[] { "Module 'C' depends on 'D' which is not enabled" }), Is.Null);
        }

        public interface IDep { }
        public sealed class Dep : IDep { }
        public sealed class Other { }

        public sealed class TwoCtors
        {
            public TwoCtors(IDep dep) { }
            // An int cannot be resolved, so the container never picks this one.
            public TwoCtors(IDep dep, int retries) { }
        }

        public sealed class WithMembers
        {
            [Inject] private Other _other;
            [Inject] public IDep Prop { get; set; }
            [Inject] private void Init(Dep dep) { }
            public WithMembers() { }
        }

        // M07-42 / M10-80: dependencies came from the greediest public constructor only.
        [Test]
        public void Dependencies_FollowTheConstructorTheContainerPicks()
        {
            Assert.That(ContainerDataProvider.DependenciesOf(typeof(TwoCtors)), Is.EqualTo(new[] { typeof(IDep) }));
        }

        [Test]
        public void Dependencies_IncludeInjectMembers()
        {
            Assert.That(ContainerDataProvider.DependenciesOf(typeof(WithMembers)),
                Is.EquivalentTo(new[] { typeof(Other), typeof(IDep), typeof(Dep) }));
        }

        [Test]
        public void AnInstanceRegistration_HasNoConstructorDependencies()
        {
            var builder = new ContainerBuilder();
            builder.RegisterInstance(typeof(TwoCtors), new TwoCtors(new Dep()));
            var container = builder.Build();
            try
            {
                var registrations = ContainerDataProvider.Instance.ExtractRegistrations(container);
                var registration = registrations.Single(r => r.ServiceType == typeof(TwoCtors));
                Assert.That(registration.Dependencies, Is.Empty, "the container never constructed it");
            }
            finally
            {
                (container as System.IDisposable)?.Dispose();
            }
        }
    }
}
