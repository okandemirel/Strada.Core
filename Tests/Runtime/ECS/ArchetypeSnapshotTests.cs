using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Archetypes;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Reactive;

namespace Strada.Core.Tests.Tests.Runtime.ECS
{
    /// <summary>
    /// M02-02: ArchetypeManager.GetEntities handed out its live tracking list, and the lazy
    /// sweep run by DestroyEntity&lt;T&gt; and Clear compacted that list while the caller was
    /// walking it: a "destroy all" left half the entities alive, a foreach threw.
    /// </summary>
    [TestFixture]
    public class ArchetypeSnapshotTests
    {
        public struct Marker : IComponent { public int Value; }
        public struct Tracked : IComponent { public int Value; }

        private sealed class MarkerDescriptor : EntityDescriptor
        {
            protected override void Define() => Add<Marker>();
        }

        private EntityManager _entities;
        private ArchetypeManager _archetypes;

        [SetUp]
        public void SetUp()
        {
            _entities = new EntityManager();
            _archetypes = new ArchetypeManager(_entities);
        }

        [TearDown]
        public void TearDown()
        {
            _archetypes?.Dispose();
            _entities?.Dispose();
        }

        [Test]
        public void DestroyAllByIndex_OverGetEntities_DestroysEveryEntity()
        {
            // Past the sweep threshold (64 pending, half the tracked count).
            _archetypes.CreateEntities<MarkerDescriptor>(200);

            var list = _archetypes.GetEntities<MarkerDescriptor>();
            for (int i = 0; i < list.Count; i++)
                _archetypes.DestroyEntity<MarkerDescriptor>(list[i]);

            Assert.That(_archetypes.GetEntityCount<MarkerDescriptor>(), Is.EqualTo(0));
            Assert.That(_entities.EntityCount, Is.EqualTo(0));
        }

        [Test]
        public void DestroyAllByForeach_OverGetEntities_DoesNotThrow()
        {
            _archetypes.CreateEntities<MarkerDescriptor>(200);

            Assert.DoesNotThrow(() =>
            {
                foreach (var entity in _archetypes.GetEntities<MarkerDescriptor>())
                    _archetypes.DestroyEntity<MarkerDescriptor>(entity);
            });
            Assert.That(_archetypes.GetEntityCount<MarkerDescriptor>(), Is.EqualTo(0));
        }

        [Test]
        public void GetEntities_IsASnapshot_LaterCreatesDoNotChangeIt()
        {
            _archetypes.CreateEntity<MarkerDescriptor>();
            var snapshot = _archetypes.GetEntities<MarkerDescriptor>();

            _archetypes.CreateEntity<MarkerDescriptor>();

            Assert.That(snapshot.Count, Is.EqualTo(1));
            Assert.That(_archetypes.GetEntities<MarkerDescriptor>().Count, Is.EqualTo(2));
        }

        [Test]
        public void GetEntities_IntoCallerList_CopiesTheLiveEntities()
        {
            var created = _archetypes.CreateEntities<MarkerDescriptor>(5);
            _entities.DestroyEntity(created[2]);
            var buffer = new List<Entity> { Entity.Null };

            _archetypes.GetEntities<MarkerDescriptor>(buffer);

            Assert.That(buffer, Is.EquivalentTo(new[] { created[0], created[1], created[3], created[4] }));
        }

        [Test]
        public void Clear_WithARemoveCallbackThatReadsTheCount_DestroysEverything()
        {
            using var reactive = new ReactiveEntityManager(_entities);
            var created = _archetypes.CreateEntities<MarkerDescriptor>(3);
            foreach (var e in created)
                reactive.AddReactiveComponent(e, new Tracked { Value = e.Index });

            // A remove callback that asks the archetype manager anything runs its lazy sweep,
            // which used to compact the list Clear was iterating.
            int observed = 0;
            using var token = reactive.OnRemove<Tracked>((_, _) => observed += _archetypes.GetEntityCount<MarkerDescriptor>() >= 0 ? 1 : 0);

            Assert.DoesNotThrow(() => _archetypes.Clear());
            Assert.That(observed, Is.EqualTo(3));
            Assert.That(_entities.EntityCount, Is.EqualTo(0));
        }
    }
}
