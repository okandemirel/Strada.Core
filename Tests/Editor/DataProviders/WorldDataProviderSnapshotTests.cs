using System.Linq;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.World;
using Strada.Core.Editor.DataProviders;

namespace Strada.Core.Editor.Tests.DataProviders
{
    /// <summary>
    /// M07-05 / M05-16: the periodic world snapshot (every 0.5 s while the Dashboard or
    /// Entity Inspector is open) boxed every component of every entity, though its readers
    /// use only the counters. Component values are fetched for the selected entity alone.
    /// </summary>
    [TestFixture]
    public class WorldDataProviderSnapshotTests
    {
        struct Health : IComponent { public int Value; }
        struct Speed : IComponent { public float Value; }

        private World _world;

        [SetUp]
        public void SetUp() => _world = new ECSBuilder().Build();

        [TearDown]
        public void TearDown() => _world.Dispose();

        [Test]
        public void Snapshot_CarriesCounters_NotAWorldDump()
        {
            var em = _world.EntityManager;
            for (int i = 0; i < 5; i++)
            {
                var e = em.CreateEntity();
                em.AddComponent(e, new Health { Value = i });
                em.AddComponent(e, new Speed { Value = i });
            }

            var provider = WorldDataProvider.Instance;
            var boxedBefore = WorldDataProvider.BoxedReadCount;
            var snapshot = provider.BuildSnapshot(_world);
            var boxed = WorldDataProvider.BoxedReadCount - boxedBefore;

            Assert.That(snapshot.EntityCount, Is.EqualTo(5));
            Assert.That(snapshot.ComponentTypeCount, Is.GreaterThanOrEqualTo(2));
            Assert.That(boxed, Is.EqualTo(0), "no component is boxed on the periodic refresh");
            Assert.That(snapshot.Entities, Is.Empty);

            // The counter is live: reading one entity's components on demand does box.
            var first = _world.EntityManager.GetAllEntities().First();
            provider.ReadEntityComponents(_world, first).ToList();
            Assert.That(WorldDataProvider.BoxedReadCount - boxedBefore, Is.EqualTo(2), "the seam counts real boxed reads");
        }
    }
}
