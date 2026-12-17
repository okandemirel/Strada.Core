using System.Collections;
using NUnit.Framework;
using Strada.Core.Sync;
using Strada.Core.DI;
using Strada.Core.ECS.Core;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    [TestFixture]
    public class ViewPoolTests
    {
        private EntityManager _entityManager;
        private IContainer _container;
        private ViewRegistry _registry;
        private GameObject _prefab;
        private Transform _poolRoot;
        private Transform _activeRoot;

        [SetUp]
        public void SetUp()
        {
            _entityManager = new EntityManager();
            var builder = new ContainerBuilder();
            _container = builder.Build();
            _registry = new ViewRegistry(_entityManager, _container);

            _prefab = new GameObject("TestViewPrefab");
            _prefab.AddComponent<TestPooledView>();

            _poolRoot = new GameObject("PoolRoot").transform;
            _activeRoot = new GameObject("ActiveRoot").transform;
        }

        [TearDown]
        public void TearDown()
        {
            _entityManager?.Dispose();
            _container?.Dispose();
            _registry?.Dispose();

            if (_prefab != null) Object.DestroyImmediate(_prefab);
            if (_poolRoot != null) Object.DestroyImmediate(_poolRoot.gameObject);
            if (_activeRoot != null) Object.DestroyImmediate(_activeRoot.gameObject);
        }

        [Test]
        public void ViewPool_Spawn_CreatesView()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var view = pool.Spawn(entity);

            Assert.IsNotNull(view);
            Assert.AreEqual(1, pool.ActiveCount);
            Assert.AreEqual(1, pool.TotalCreated);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_Spawn_BindsEntity()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var view = pool.Spawn(entity);

            Assert.AreEqual(entity.Index, view.Entity.Index);
            Assert.IsTrue(view.IsBound);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_Despawn_ReturnsToPool()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var view = pool.Spawn(entity);
            pool.Despawn(view);

            Assert.AreEqual(0, pool.ActiveCount);
            Assert.AreEqual(1, pool.AvailableCount);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_Despawn_UnbindsEntity()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var view = pool.Spawn(entity);
            pool.Despawn(view);

            Assert.IsFalse(view.IsBound);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_RespawnFromPool_ReusesInstance()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity1 = _entityManager.CreateEntity();
            var view1 = pool.Spawn(entity1);
            pool.Despawn(view1);

            var entity2 = _entityManager.CreateEntity();
            var view2 = pool.Spawn(entity2);

            Assert.AreSame(view1, view2);
            Assert.AreEqual(1, pool.TotalCreated);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_Prewarm_PreallocatesViews()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot, initialSize: 5);

            Assert.AreEqual(5, pool.AvailableCount);
            Assert.AreEqual(5, pool.TotalCreated);

            pool.Dispose();
        }

        // M10-33: prewarming never fills the pool past its maxSize.
        [Test]
        public void ViewPool_Prewarm_StopsAtMaxSize()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot, initialSize: 5, maxSize: 2);

            Assert.AreEqual(2, pool.AvailableCount);
            Assert.AreEqual(2, pool.TotalCreated);
            pool.Prewarm(3);
            Assert.AreEqual(2, pool.AvailableCount);
            Assert.AreEqual(2, pool.TotalCreated);

            pool.Dispose();
        }

        // M10-32: a view destroyed because the pool is full is no longer counted as created,
        // as ObjectPool already does for an instance it discards.
        [Test]
        public void ViewPool_DespawnOverTheCap_StopsCountingTheDestroyedView()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot, maxSize: 1);

            var a = pool.Spawn(_entityManager.CreateEntity());
            var b = pool.Spawn(_entityManager.CreateEntity());
            Assert.AreEqual(2, pool.TotalCreated);
            pool.Despawn(a);
            pool.Despawn(b);

            Assert.AreEqual(1, pool.AvailableCount);
            Assert.AreEqual(0, pool.ActiveCount);
            Assert.AreEqual(1, pool.TotalCreated, "the view over the cap was destroyed");

            pool.Dispose();
        }

        // M10-32: a prewarmed view is idle in the pool like a despawned one, so despawning it
        // is the same double despawn and must not push it a second time.
        [Test]
        public void ViewPool_DespawnOfAPrewarmedView_IsIgnoredAsADoubleDespawn()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot, initialSize: 1);
            var idle = _poolRoot.GetChild(0).GetComponent<TestPooledView>();

            pool.Despawn(idle);

            Assert.AreEqual(1, pool.AvailableCount, "pushed once, not twice");
            var first = pool.Spawn(_entityManager.CreateEntity());
            var second = pool.Spawn(_entityManager.CreateEntity());
            Assert.AreNotSame(first, second, "one instance must never be handed out twice");

            pool.Dispose();
        }

        [Test]
        public void ViewPool_DespawnAll_ReturnsAllToPool()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            for (int i = 0; i < 5; i++)
            {
                var entity = _entityManager.CreateEntity();
                pool.Spawn(entity);
            }

            pool.DespawnAll();

            Assert.AreEqual(0, pool.ActiveCount);
            Assert.AreEqual(5, pool.AvailableCount);

            pool.Dispose();
        }

        [UnityTest]
        public IEnumerator ViewPool_Clear_DestroysAllViews()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot, initialSize: 3);
            var pooled = _poolRoot.GetComponentsInChildren<TestPooledView>(true);
            Assert.AreEqual(3, pooled.Length, "the prewarmed views wait under the pool root");

            pool.Clear();

            Assert.AreEqual(0, pool.AvailableCount);
            Assert.AreEqual(0, pool.TotalCreated);

            // M09-72: the counters alone passed for a Clear that forgot the GameObjects.
            // Object.Destroy takes effect at the end of the frame.
            yield return null;
            foreach (var view in pooled)
                Assert.IsTrue(view == null, "a cleared pool must destroy the views it held");

            pool.Dispose();
        }

        [Test]
        public void ViewPool_SpawnWithPosition_SetsTransform()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var position = new Vector3(1, 2, 3);
            var rotation = Quaternion.Euler(45, 90, 0);

            var view = pool.Spawn(entity, position, rotation);

            Assert.AreEqual(position, view.transform.position);
            Assert.AreEqual(rotation.eulerAngles, view.transform.rotation.eulerAngles);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_DespawnByEntity_FindsAndDespawns()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            pool.Spawn(entity);

            pool.Despawn(entity);

            Assert.AreEqual(0, pool.ActiveCount);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_RegistersWithRegistry()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var view = pool.Spawn(entity);

            var registeredView = _registry.GetView(entity);

            Assert.AreSame(view, registeredView);

            pool.Dispose();
        }

        [Test]
        public void ViewPool_Despawn_UnregistersFromRegistry()
        {
            var pool = new ViewPool<TestPooledView>(
                _prefab, _container, _entityManager, _registry,
                _poolRoot, _activeRoot);

            var entity = _entityManager.CreateEntity();
            var view = pool.Spawn(entity);
            pool.Despawn(view);

            var registeredView = _registry.GetView(entity);

            Assert.IsNull(registeredView);

            pool.Dispose();
        }

        private class TestPooledView : EntityView
        {
            protected override void OnBind() { }
            protected override void OnUnbind() { }
        }

        private class DisposesItsPoolView : EntityView
        {
            public static System.Action OnUnbindHook;
            public int UnbindCalls;
            protected override void OnBind() { }
            protected override void OnUnbind() { UnbindCalls++; OnUnbindHook?.Invoke(); }
        }

        /// <summary>
        /// Dispose → Clear → Despawn → Unbind → OnUnbind → pool.Dispose again: the pool's
        /// disposed flag is set only after Clear (RT-02), so this chain re-entered without end.
        /// </summary>
        [Test]
        public void Dispose_ReenteredFromOnUnbind_CompletesOnce()
        {
            var prefab = new GameObject("ReentrantPrefab");
            prefab.AddComponent<DisposesItsPoolView>();
            try
            {
                var pool = new ViewPool<DisposesItsPoolView>(prefab, _container, _entityManager, _registry, _poolRoot, _activeRoot);
                var view = pool.Spawn(_entityManager.CreateEntity());
                DisposesItsPoolView.OnUnbindHook = () => pool.Dispose();

                pool.Dispose();

                Assert.That(view.UnbindCalls, Is.EqualTo(1));
                Assert.That(pool.ActiveCount, Is.EqualTo(0));
            }
            finally
            {
                DisposesItsPoolView.OnUnbindHook = null;
                Object.DestroyImmediate(prefab);
            }
        }

        [Test]
        public void Despawn_WhosOnUnbindDisposesThePool_DoesNotPutTheViewBackIntoADeadPool()
        {
            var prefab = new GameObject("DespawnDisposesPrefab");
            prefab.AddComponent<DisposesItsPoolView>();
            try
            {
                var pool = new ViewPool<DisposesItsPoolView>(prefab, _container, _entityManager, _registry, _poolRoot, _activeRoot);
                var view = pool.Spawn(_entityManager.CreateEntity());
                DisposesItsPoolView.OnUnbindHook = () => pool.Dispose();

                pool.Despawn(view);

                Assert.That(pool.ActiveCount, Is.EqualTo(0));
                Assert.That(pool.AvailableCount, Is.EqualTo(0), "a pool disposed during the callback must not keep the view");
            }
            finally
            {
                DisposesItsPoolView.OnUnbindHook = null;
                Object.DestroyImmediate(prefab);
            }
        }

        [Test]
        public void Unbind_ReenteredFromOnUnbind_RunsOnce()
        {
            var go = new GameObject("ReentrantView");
            try
            {
                var view = go.AddComponent<DisposesItsPoolView>();
                view.Bind(_container, _entityManager, _entityManager.CreateEntity());
                DisposesItsPoolView.OnUnbindHook = () => view.Unbind();

                view.Unbind();

                Assert.That(view.UnbindCalls, Is.EqualTo(1));
                Assert.That(view.IsBound, Is.False);
            }
            finally
            {
                DisposesItsPoolView.OnUnbindHook = null;
                Object.DestroyImmediate(go);
            }
        }
    }
}
