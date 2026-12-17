using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Core
{
    /// <summary>
    /// Snapshot round-trips through EntityManager.CaptureState/RestoreState plus boxed
    /// component restore — the path the Time Machine window uses.
    ///   EDX-01: components were lost on restore (Set on an emptied storage threw, the
    ///           warning wrapper swallowed it).
    ///   ECS-04: destroyed slots were not returned to the free list, so every restore grew
    ///           the index space.
    ///   ECS-05: a bad snapshot was applied after the live world had already been cleared.
    /// </summary>
    [TestFixture]
    public class EntityManagerRestoreTests
    {
        struct Health : IComponent { public int Value; }
        struct Position : IComponent { public float X; }

        private EntityManager _manager;

        [SetUp]
        public void SetUp() => _manager = new EntityManager();

        [TearDown]
        public void TearDown() => _manager.Dispose();

        /// <summary>What WorldSnapshot.Capture records, at the EntityManager level.</summary>
        private (int next, int[] active, int[] versions, Dictionary<int, Dictionary<Type, object>> data) Capture()
        {
            _manager.CaptureState(out var next, out var active, out var versions);
            var data = new Dictionary<int, Dictionary<Type, object>>();
            foreach (var index in active)
            {
                var components = new Dictionary<Type, object>();
                foreach (var type in _manager.Store.GetComponentTypes())
                    if (_manager.Store.HasComponent(index, type))
                        components[type] = _manager.Store.GetComponentBoxed(index, type);
                data[index] = components;
            }
            return (next, active, versions, data);
        }

        private List<string> Restore((int next, int[] active, int[] versions, Dictionary<int, Dictionary<Type, object>> data) snapshot)
        {
            _manager.RestoreState(snapshot.next, snapshot.active, snapshot.versions);
            var errors = new List<string>();
            foreach (var entity in snapshot.data)
                foreach (var component in entity.Value)
                    if (!_manager.Store.RestoreComponentBoxed(entity.Key, component.Key, component.Value, out var error))
                        errors.Add(error);
            return errors;
        }

        [Test]
        public void RoundTrip_RestoresEntitiesAndTheirComponents()
        {
            var a = _manager.CreateEntity();
            var b = _manager.CreateEntity();
            _manager.AddComponent(a, new Health { Value = 97 });
            _manager.AddComponent(b, new Health { Value = 12 });
            _manager.AddComponent(b, new Position { X = 3.5f });
            var snapshot = Capture();

            // The world moves on: b loses health, a is destroyed, a new entity appears.
            _manager.GetComponentRef<Health>(b).Value = 1;
            _manager.DestroyEntity(a);
            var c = _manager.CreateEntity();
            _manager.AddComponent(c, new Health { Value = 5 });

            var errors = Restore(snapshot);

            Assert.That(errors, Is.Empty);
            Assert.That(_manager.Exists(a), Is.True);
            Assert.That(_manager.Exists(b), Is.True);
            Assert.That(_manager.Exists(c), Is.False, "an entity created after the snapshot is gone");
            Assert.That(_manager.HasComponent<Health>(a), Is.True, "EDX-01: the component must come back, not just the entity");
            Assert.That(_manager.GetComponent<Health>(a).Value, Is.EqualTo(97));
            Assert.That(_manager.GetComponent<Health>(b).Value, Is.EqualTo(12));
            Assert.That(_manager.GetComponent<Position>(b).X, Is.EqualTo(3.5f));
            Assert.That(_manager.EntityCount, Is.EqualTo(2));
        }

        [Test]
        public void RoundTrip_ReissuesADestroyedSlot_InsteadOfGrowingTheIndexSpace()
        {
            var a = _manager.CreateEntity();   // index 1
            var b = _manager.CreateEntity();   // index 2
            _manager.DestroyEntity(a);
            var snapshot = Capture();          // next = 3, active = [2]

            Restore(snapshot);
            var reissued = _manager.CreateEntity();

            Assert.That(reissued.Index, Is.EqualTo(1), "ECS-04: the destroyed slot below nextEntityIndex must be reused");
            Assert.That(reissued.Version, Is.GreaterThan(a.Version), "and it must not resurrect the old handle");
            Assert.That(_manager.Exists(a), Is.False);
            Assert.That(_manager.Exists(b), Is.True);
        }

        [Test]
        public void RestoreComponentBoxed_AddsWhenMissing_OverwritesWhenPresent()
        {
            var e = _manager.CreateEntity();
            Assert.That(_manager.Store.RestoreComponentBoxed(e.Index, typeof(Health), new Health { Value = 3 }, out var error), Is.True, error);
            Assert.That(_manager.GetComponent<Health>(e).Value, Is.EqualTo(3));

            Assert.That(_manager.Store.RestoreComponentBoxed(e.Index, typeof(Health), new Health { Value = 4 }, out error), Is.True, error);
            Assert.That(_manager.GetComponent<Health>(e).Value, Is.EqualTo(4));
        }

        [Test]
        public void RestoreComponentBoxed_WrongType_ReportsInsteadOfThrowingOrLogging()
        {
            var e = _manager.CreateEntity();

            var ok = _manager.Store.RestoreComponentBoxed(e.Index, typeof(Health), new Position { X = 1 }, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("Health"));
            Assert.That(_manager.HasComponent<Health>(e), Is.False);
        }

        [Test]
        public void RestoreState_RejectsABadSnapshot_BeforeTouchingTheWorld()
        {
            var a = _manager.CreateEntity();
            _manager.AddComponent(a, new Health { Value = 42 });
            var (next, _, versions, _) = Capture();

            var duplicate = new[] { 1, 1 };
            var beyondNext = new[] { 1, 5 };
            var zero = new[] { 0 };
            var shortVersions = new int[next - 1];

            Assert.Throws<ArgumentException>(() => _manager.RestoreState(next, duplicate, versions));
            Assert.Throws<ArgumentException>(() => _manager.RestoreState(next, beyondNext, versions));
            Assert.Throws<ArgumentException>(() => _manager.RestoreState(next, zero, versions));
            Assert.Throws<ArgumentException>(() => _manager.RestoreState(next, new[] { 1 }, shortVersions));

            Assert.That(_manager.Exists(a), Is.True, "ECS-05: the live world must survive a rejected snapshot");
            Assert.That(_manager.EntityCount, Is.EqualTo(1));
            Assert.That(_manager.GetComponent<Health>(a).Value, Is.EqualTo(42));
        }

        struct Managed : IComponent { public string Name; }

        [Test]
        public void RestoreState_RejectsAnIssuedSlotWithoutAVersion()
        {
            var a = _manager.CreateEntity();
            var (next, active, versions, _) = Capture();
            // Slot 1 was issued (it is below next) but the snapshot claims no version for it.
            var broken = (int[])versions.Clone();
            broken[a.Index] = 0;

            Assert.Throws<ArgumentException>(() => _manager.RestoreState(next, active, broken));
            Assert.That(_manager.Exists(a), Is.True);
        }

        [Test]
        public void RestoreComponentBoxed_RejectsAManagedComponentType()
        {
            var e = _manager.CreateEntity();

            var ok = _manager.Store.RestoreComponentBoxed(e.Index, typeof(Managed), new Managed { Name = "x" }, out var error);

            Assert.That(ok, Is.False);
            Assert.That(error, Does.Contain("unmanaged"));
        }

        [Test]
        public void ValidateRestoreState_NamesTheProblem()
        {
            Assert.That(EntityManager.ValidateRestoreState(3, new[] { 1, 1 }, new[] { 0, 1, 1 }), Does.Contain("more than once"));
            Assert.That(EntityManager.ValidateRestoreState(3, new[] { 3 }, new[] { 0, 1, 1 }), Does.Contain("outside"));
            Assert.That(EntityManager.ValidateRestoreState(3, new[] { 1 }, new int[2]), Does.Contain("versions.Length"));
            Assert.That(EntityManager.ValidateRestoreState(3, new[] { 1 }, new int[3]), Does.Contain("version 0"));
            Assert.That(EntityManager.ValidateRestoreState(3, new[] { 1 }, new[] { 0, 1, 1 }), Is.Null);
        }
    }
}
