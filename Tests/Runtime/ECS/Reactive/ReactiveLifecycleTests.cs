using System;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Reactive;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Reactive
{
    /// <summary>
    /// ECS-02: destroying or clearing through the plain EntityManager left the reactive
    /// storages untouched, so the next entity issued the same index inherited the old
    /// reactive components. ECS-03: an OnRemove callback that touched a new component type
    /// mutated the storage dictionary mid-enumeration and left the entity half-destroyed.
    /// </summary>
    [TestFixture]
    public class ReactiveLifecycleTests
    {
        struct Health : IComponent { public int Value; }
        struct Marker : IComponent { public int Value; }

        private EntityManager _entities;
        private ReactiveEntityManager _reactive;

        [SetUp]
        public void SetUp()
        {
            _entities = new EntityManager();
            _reactive = new ReactiveEntityManager(_entities);
        }

        [TearDown]
        public void TearDown()
        {
            _reactive.Dispose();
            _entities.Dispose();
        }

        [Test]
        public void DestroyThroughThePlainManager_RemovesReactiveComponents_AndNotifies()
        {
            var e = _reactive.CreateEntity();
            _reactive.AddReactiveComponent(e, new Health { Value = 97 });
            var removed = 0;
            using var token = _reactive.OnRemove<Health>((_, __) => removed++);

            _entities.DestroyEntity(e);              // not through the reactive wrapper

            Assert.That(removed, Is.EqualTo(1));
            var reborn = _reactive.CreateEntity();  // reuses the index
            Assert.That(reborn.Index, Is.EqualTo(e.Index));
            Assert.That(_reactive.GetReactiveStorage<Health>().Contains(reborn.Index), Is.False,
                "ECS-02: the new entity must not inherit the old entity's reactive component");
        }

        [Test]
        public void ClearThroughThePlainManager_EmptiesReactiveStorages()
        {
            var e = _reactive.CreateEntity();
            _reactive.AddReactiveComponent(e, new Health { Value = 1 });

            _entities.Clear();

            Assert.That(_reactive.GetReactiveStorage<Health>().Count, Is.EqualTo(0));
        }

        [Test]
        public void OnRemoveCallbackThatOpensANewStorage_DoesNotBreakDestruction()
        {
            var e = _reactive.CreateEntity();
            _reactive.AddReactiveComponent(e, new Health { Value = 5 });
            using var token = _reactive.OnRemove<Health>((index, _) =>
            {
                // A component type nobody has used yet: creates a storage during the walk.
                _reactive.GetReactiveStorage<Marker>();
            });

            Assert.DoesNotThrow(() => _reactive.DestroyEntity(e));

            Assert.That(_entities.Exists(e), Is.False, "ECS-03: the entity must be destroyed, not left half-alive");
            Assert.That(_reactive.GetReactiveStorage<Health>().Contains(e.Index), Is.False);
        }

        [Test]
        public void DisposingTheWrapper_DetachesItFromTheManager()
        {
            var e = _reactive.CreateEntity();
            _reactive.AddReactiveComponent(e, new Health { Value = 5 });
            _reactive.Dispose();
            _reactive = new ReactiveEntityManager(_entities);   // TearDown disposes this one

            Assert.DoesNotThrow(() => _entities.DestroyEntity(e));
        }
    }
}
