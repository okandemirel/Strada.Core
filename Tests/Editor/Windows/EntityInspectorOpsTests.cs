using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Editor.Windows;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// EDX-05: the Entity Inspector reached the EntityManager by reflection against a shape
    /// it no longer has, so Delete did nothing and every version read 0. These are the
    /// typed operations the window now uses.
    /// </summary>
    [TestFixture]
    public class EntityInspectorOpsTests
    {
        private EntityManager _manager;

        [SetUp]
        public void SetUp() => _manager = new EntityManager();

        [TearDown]
        public void TearDown() => _manager.Dispose();

        [Test]
        public void CreateEntity_ReturnsALiveIndex()
        {
            int index = EntityInspectorOps.CreateEntity(_manager);
            Assert.That(index, Is.GreaterThanOrEqualTo(0));
            Assert.That(_manager.ExistsIndex(index), Is.True);
        }

        [Test]
        public void TryDestroyEntity_DestroysOnceAndReportsAbsence()
        {
            int index = EntityInspectorOps.CreateEntity(_manager);

            Assert.That(EntityInspectorOps.TryDestroyEntity(_manager, index), Is.True);
            Assert.That(_manager.ExistsIndex(index), Is.False);
            Assert.That(EntityInspectorOps.TryDestroyEntity(_manager, index), Is.False, "nothing is live at that index any more");
        }

        [Test]
        public void VersionOf_TracksReuseOfAnIndex()
        {
            var first = _manager.CreateEntity();
            int v1 = EntityInspectorOps.VersionOf(_manager, first.Index);
            Assert.That(v1, Is.EqualTo(first.Version));

            _manager.DestroyEntity(first);
            Assert.That(EntityInspectorOps.VersionOf(_manager, first.Index), Is.EqualTo(0), "a dead slot has no version to show");

            var second = _manager.CreateEntity();
            Assert.That(second.Index, Is.EqualTo(first.Index), "the index is recycled");
            Assert.That(EntityInspectorOps.VersionOf(_manager, second.Index), Is.EqualTo(second.Version));
            Assert.That(second.Version, Is.Not.EqualTo(v1));
        }

        [Test]
        public void WithoutAManager_EverythingIsANoOp()
        {
            Assert.That(EntityInspectorOps.CreateEntity(null), Is.EqualTo(-1));
            Assert.That(EntityInspectorOps.TryDestroyEntity(null, 0), Is.False);
            Assert.That(EntityInspectorOps.VersionOf(null, 0), Is.EqualTo(0));
        }
    }
}
