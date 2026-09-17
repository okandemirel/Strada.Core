using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.World;
using Strada.Core.Editor.Windows;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// EDX-01: the Time Machine's WorldSnapshot.Restore brought the entities back without
    /// their components. The window restores through this class for every timeline step
    /// and for the return to live state, so it must round-trip values and refuse a bad
    /// snapshot without touching the live world.
    /// </summary>
    [TestFixture]
    public class WorldSnapshotRestoreTests
    {
        struct Health : IComponent { public int Value; }

        private World _world;

        [SetUp]
        public void SetUp() => _world = new ECSBuilder().Build();

        [TearDown]
        public void TearDown() => _world.Dispose();

        [Test]
        public void Restore_BringsComponentsBack()
        {
            var em = _world.EntityManager;
            var e = em.CreateEntity();
            em.AddComponent(e, new Health { Value = 97 });

            var snapshot = new WorldSnapshot();
            snapshot.Capture(_world);

            em.GetComponentRef<Health>(e).Value = 1;
            var later = em.CreateEntity();

            var result = snapshot.Restore(_world);

            Assert.That(result.Succeeded, Is.True, string.Join("\n", result.Errors));
            Assert.That(result.ComponentsRestored, Is.EqualTo(1));
            Assert.That(em.Exists(e), Is.True);
            Assert.That(em.Exists(later), Is.False);
            Assert.That(em.HasComponent<Health>(e), Is.True, "the component, not only the entity, must come back");
            Assert.That(em.GetComponent<Health>(e).Value, Is.EqualTo(97));
        }

        [Test]
        public void Restore_RejectsABadSnapshot_AndLeavesTheWorldAlone()
        {
            var em = _world.EntityManager;
            var e = em.CreateEntity();
            em.AddComponent(e, new Health { Value = 5 });

            var snapshot = new WorldSnapshot();
            snapshot.Capture(_world);
            snapshot.ActiveIndices = new[] { e.Index, e.Index };   // corrupted: duplicate

            var result = snapshot.Restore(_world);

            Assert.That(result.Applied, Is.False);
            Assert.That(result.Errors, Has.Count.EqualTo(1));
            Assert.That(em.Exists(e), Is.True);
            Assert.That(em.GetComponent<Health>(e).Value, Is.EqualTo(5));
        }
    }
}
