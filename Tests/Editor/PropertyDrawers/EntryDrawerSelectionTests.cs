using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS.World;
using Strada.Core.Editor.PropertyDrawers;
using Strada.Core.Modules;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Tests.PropertyDrawers
{
    /// <summary>
    /// M07-40: picking a system in the SystemEntry dropdown set only the type, so the phase,
    /// order, category and description of the previous system stayed. M07-41: the service
    /// dropdown offered open generic definitions, and changing the interface left an
    /// implementation that no longer implements it.
    /// </summary>
    [TestFixture]
    public class EntryDrawerSelectionTests
    {
        public interface IFirst { }
        public interface ISecond { }
        public class FirstImpl : IFirst { }
        public class Repository<T> : IFirst { }

        public class SampleModule : ModuleConfig
        {
            public void Fill()
            {
                _systems = new List<SystemEntry> { new SystemEntry(typeof(string), UpdatePhase.LateUpdate, 7) };
                _services = new List<ServiceEntry> { new ServiceEntry(typeof(IFirst), typeof(FirstImpl)) };
            }
        }

        SampleModule _module;

        [SetUp]
        public void SetUp()
        {
            _module = ScriptableObject.CreateInstance<SampleModule>();
            _module.Fill();
        }

        [TearDown]
        public void TearDown()
        {
            if (_module != null) UnityEngine.Object.DestroyImmediate(_module);
        }

        [Test]
        public void PickingASystem_TakesItsPhaseOrderCategoryAndDescription()
        {
            using var so = new SerializedObject(_module);
            var entry = so.FindProperty("_systems").GetArrayElementAtIndex(0);
            var info = new Strada.Core.Modules.SystemInfo(typeof(int), "Combat", "Damage", "Applies damage", UpdatePhase.FixedUpdate, 42);

            SystemEntryDrawer.ApplySystemInfo(entry, info);

            var stored = _module.Systems[0];
            so.Update();
            Assert.That(entry.FindPropertyRelative("_systemType._assemblyQualifiedName").stringValue,
                Is.EqualTo(typeof(int).AssemblyQualifiedName));
            Assert.That(stored.Phase, Is.EqualTo(UpdatePhase.FixedUpdate));
            Assert.That(stored.Order, Is.EqualTo(42));
            Assert.That(stored.Category, Is.EqualTo("Damage"));
            Assert.That(stored.Description, Is.EqualTo("Applies damage"));
        }

        [Test]
        public void OpenGenericDefinitions_AreNotCandidates()
        {
            Assert.That(ServiceEntryDrawer.IsCandidate(typeof(Repository<>)), Is.False);
            Assert.That(ServiceEntryDrawer.IsCandidate(typeof(FirstImpl)), Is.True);
            Assert.That(ServiceEntryDrawer.IsCandidate(typeof(IFirst)), Is.True);
        }

        [Test]
        public void ChangingTheInterface_ClearsAnImplementationThatNoLongerFits()
        {
            using var so = new SerializedObject(_module);
            var entry = so.FindProperty("_services").GetArrayElementAtIndex(0);

            ServiceEntryDrawer.SetInterface(entry, typeof(ISecond));

            Assert.That(entry.FindPropertyRelative("_implementationType._assemblyQualifiedName").stringValue, Is.Empty);
        }

        [Test]
        public void ChangingTheInterface_KeepsAnImplementationThatStillFits()
        {
            using var so = new SerializedObject(_module);
            var entry = so.FindProperty("_services").GetArrayElementAtIndex(0);

            ServiceEntryDrawer.SetInterface(entry, typeof(IFirst));

            Assert.That(entry.FindPropertyRelative("_implementationType._assemblyQualifiedName").stringValue,
                Is.EqualTo(typeof(FirstImpl).AssemblyQualifiedName));
        }
    }
}
