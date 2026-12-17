using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.World;
using Strada.Core.Editor.HotReload;

namespace Strada.Core.Editor.Tests.HotReload
{
    /// <summary>
    /// EDX-02: the hot-reload snapshot identified entities by index alone, so an entity
    /// destroyed and re-created during the reload received the dead entity's components.
    /// The snapshot now carries the version and restores only a matching identity.
    /// </summary>
    [TestFixture]
    public class EntityStatePreserverVersionTests
    {
        struct Health : IComponent { public int Value; }

        private World _world;

        [SetUp]
        public void SetUp() => _world = new ECSBuilder().AsCurrent().Build();

        [TearDown]
        public void TearDown() => _world.Dispose();

        [Test]
        public void Restore_BringsAValueBackToTheSameEntity()
        {
            var em = _world.EntityManager;
            var e = em.CreateEntity();
            em.AddComponent(e, new Health { Value = 40 });

            var snapshot = EntityStatePreserver.CaptureState();
            em.GetComponentRef<Health>(e).Value = 1;

            Assert.That(EntityStatePreserver.RestoreState(snapshot), Is.True);
            Assert.That(em.GetComponent<Health>(e).Value, Is.EqualTo(40));
        }

        [Test]
        public void Restore_SkipsAnIndexReusedByADifferentEntity()
        {
            var em = _world.EntityManager;
            var e = em.CreateEntity();
            em.AddComponent(e, new Health { Value = 40 });

            var snapshot = EntityStatePreserver.CaptureState();
            Assert.That(snapshot.Entities[0].EntityVersion, Is.EqualTo(e.Version), "the snapshot records the version");

            em.DestroyEntity(e);
            var reborn = em.CreateEntity();
            Assert.That(reborn.Index, Is.EqualTo(e.Index), "the index is recycled");
            em.AddComponent(reborn, new Health { Value = 1 });

            Assert.That(EntityStatePreserver.RestoreState(snapshot), Is.True, "a skipped entity is not a failure");
            Assert.That(em.GetComponent<Health>(reborn).Value, Is.EqualTo(1), "the new entity must not inherit the dead one's values");
        }
    }
}
