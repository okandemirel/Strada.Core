using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Unity.Collections;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Jobs
{
    /// <summary>
    /// M02-03 (documented, not fixed): EntityCommandBuffer is a mutable struct, and a by-value
    /// copy does not share its deferred-entity counter. The documented use is by ref; these
    /// tests pin that use.
    /// </summary>
    [TestFixture]
    public class EntityCommandBufferCopyTests
    {
        public struct Tag : IComponent { public int Value; }

        private EntityManager _entities;

        [SetUp]
        public void SetUp()
        {
            _entities = new EntityManager();
            ComponentPlayback.EnsureHandler<Tag>();
        }

        [TearDown]
        public void TearDown() => _entities?.Dispose();

        // A helper as the docs ask for it: the buffer is passed by ref.
        private static int Spawn(ref EntityCommandBuffer ecb, int value)
        {
            int e = ecb.CreateEntity();
            ecb.AddComponent(e, new Tag { Value = value });
            return e;
        }

        [Test]
        public void HelperTakingTheBufferByRef_IssuesDistinctDeferredIndices()
        {
            var ecb = new EntityCommandBuffer(Allocator.TempJob);
            try
            {
                int first = Spawn(ref ecb, 10);
                int second = Spawn(ref ecb, 20);

                Assert.That(second, Is.Not.EqualTo(first));
                Assert.That(ecb.CreatedEntityCount, Is.EqualTo(2));
                Assert.That(ecb.CommandCount, Is.EqualTo(4));

                ecb.Playback(_entities);

                var seen = new System.Collections.Generic.List<int>();
                foreach (var index in _entities.GetAllEntities())
                    seen.Add(_entities.GetComponent<Tag>(_entities.GetEntity(index)).Value);
                Assert.That(seen, Is.EquivalentTo(new[] { 10, 20 }));
            }
            finally
            {
                ecb.Dispose();
            }
        }

        [Test]
        public void DefaultBuffer_ReportsNoCommands()
        {
            var ecb = default(EntityCommandBuffer);
            Assert.That(ecb.CommandCount, Is.EqualTo(0));
            Assert.That(ecb.CreatedEntityCount, Is.EqualTo(0));
            Assert.That(ecb.IsCreated, Is.False);
        }
    }
}
