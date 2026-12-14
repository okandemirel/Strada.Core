using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.ECS.Core;
using Strada.Core.Sync;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// M03-02: ViewRegistry kept one view per entity although PoolManager shares one registry
    /// across every per-type pool, so a second view type for the same entity hid the first,
    /// and unregistering either removed the other's mapping.
    /// M03-03: ViewPool trusted the entity key read back from a view at despawn time; a view
    /// unbound beforehand left a stale slot index behind, and Despawn(Entity) then despawned
    /// another entity's view.
    /// </summary>
    [TestFixture]
    public class ViewIdentityTests
    {
        public sealed class CharacterView : EntityView { protected override void OnBind() { } }
        public sealed class HealthBarView : EntityView { protected override void OnBind() { } }

        private EntityManager _entities;
        private IContainer _container;
        private ViewRegistry _registry;
        private GameObject _characterPrefab;
        private GameObject _healthBarPrefab;
        private Transform _root;

        [SetUp]
        public void SetUp()
        {
            _entities = new EntityManager();
            _container = new ContainerBuilder().Build();
            _registry = new ViewRegistry(_entities, _container);
            _characterPrefab = new GameObject("CharacterPrefab");
            _characterPrefab.AddComponent<CharacterView>();
            _healthBarPrefab = new GameObject("HealthBarPrefab");
            _healthBarPrefab.AddComponent<HealthBarView>();
            _root = new GameObject("Root").transform;
        }

        [TearDown]
        public void TearDown()
        {
            _registry?.Dispose();
            _container?.Dispose();
            _entities?.Dispose();
            Object.DestroyImmediate(_characterPrefab);
            Object.DestroyImmediate(_healthBarPrefab);
            Object.DestroyImmediate(_root.gameObject);
        }

        private ViewPool<T> Pool<T>(GameObject prefab) where T : EntityView
            => new ViewPool<T>(prefab, _container, _entities, _registry, _root, _root);

        // --- M03-02 -------------------------------------------------------------------------

        [Test]
        public void TwoViewTypesForOneEntity_AreBothFoundByType()
        {
            var characters = Pool<CharacterView>(_characterPrefab);
            var bars = Pool<HealthBarView>(_healthBarPrefab);
            var e = _entities.CreateEntity();

            var character = characters.Spawn(e);
            var bar = bars.Spawn(e);

            Assert.That(_registry.GetView<CharacterView>(e), Is.SameAs(character));
            Assert.That(_registry.GetView<HealthBarView>(e), Is.SameAs(bar));
            Assert.That(_registry.TryGetView<CharacterView>(e, out var found), Is.True);
            Assert.That(found, Is.SameAs(character));

            characters.Dispose();
            bars.Dispose();
        }

        [Test]
        public void DespawningOneViewType_LeavesTheOtherViewOfThatEntityRegistered()
        {
            var characters = Pool<CharacterView>(_characterPrefab);
            var bars = Pool<HealthBarView>(_healthBarPrefab);
            var e = _entities.CreateEntity();

            var character = characters.Spawn(e);
            var bar = bars.Spawn(e);
            characters.Despawn(character);

            Assert.That(_registry.HasView(e), Is.True, "the health bar is still live");
            Assert.That(_registry.GetView<HealthBarView>(e), Is.SameAs(bar));
            Assert.That(_registry.GetView(e), Is.SameAs(bar));
            Assert.That(_registry.GetView<CharacterView>(e), Is.Null);

            bars.Despawn(bar);
            Assert.That(_registry.HasView(e), Is.False);

            characters.Dispose();
            bars.Dispose();
        }

        [Test]
        public void UnregisterByEntity_RemovesEveryViewOfThatEntity()
        {
            var characters = Pool<CharacterView>(_characterPrefab);
            var bars = Pool<HealthBarView>(_healthBarPrefab);
            var e = _entities.CreateEntity();
            characters.Spawn(e);
            bars.Spawn(e);

            _registry.Unregister(e);

            Assert.That(_registry.HasView(e), Is.False);
            Assert.That(_registry.ViewCount, Is.EqualTo(0));

            characters.Dispose();
            bars.Dispose();
        }

        [Test]
        public void ReRegisteringAnOlderView_MakesItTheEntitysView_AgainWithoutChangingMembership()
        {
            var e = _entities.CreateEntity();
            var a = new GameObject("a").AddComponent<CharacterView>();
            var b = new GameObject("b").AddComponent<CharacterView>();
            try
            {
                _registry.Register(a, e);
                _registry.Register(b, e);
                _registry.Register(a, e);

                Assert.That(_registry.GetView(e), Is.SameAs(a));
                Assert.That(_registry.GetView<EntityView>(e), Is.SameAs(a));
                Assert.That(_registry.ViewCount, Is.EqualTo(2));

                _registry.Unregister(a);
                Assert.That(_registry.GetView(e), Is.SameAs(b), "b is still registered");
            }
            finally
            {
                _registry.Unregister(e);
                Object.DestroyImmediate(a.gameObject);
                Object.DestroyImmediate(b.gameObject);
            }
        }

        // --- M03-03 -------------------------------------------------------------------------

        [Test]
        public void DespawnOfAViewUnboundBeforehand_DoesNotLetItsEntityDespawnAnotherView()
        {
            var pool = Pool<CharacterView>(_characterPrefab);
            var a = _entities.CreateEntity();
            var b = _entities.CreateEntity();
            var viewA = pool.Spawn(a);
            var viewB = pool.Spawn(b);

            viewA.Unbind();
            pool.Despawn(viewA);
            pool.Despawn(a);   // a's view is already gone: this must not reach b's

            Assert.That(pool.ActiveCount, Is.EqualTo(1));
            Assert.That(viewB.IsBound, Is.True, "Despawn(a) despawned b's view");
            Assert.That(viewB.Entity, Is.EqualTo(b));

            pool.Dispose();
        }

        [Test]
        public void SwappedInViewUnboundBeforehand_IsStillReachableByItsEntity()
        {
            var pool = Pool<CharacterView>(_characterPrefab);
            var a = _entities.CreateEntity();
            var b = _entities.CreateEntity();
            var viewA = pool.Spawn(a);
            var viewB = pool.Spawn(b);

            // b's view moves into a's slot; its key must move with it even though its Entity
            // reads default now.
            viewB.Unbind();
            pool.Despawn(viewA);
            pool.Despawn(b);

            Assert.That(pool.ActiveCount, Is.EqualTo(0), "b's view was left active and unreachable");

            pool.Dispose();
        }
    }
}
