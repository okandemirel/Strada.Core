using System;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Sync;
using Strada.Core.Tests.Tests.Runtime.Performance;
using UnityEngine;

namespace Strada.Core.Tests.Benchmarks
{
    [TestFixture]
    [Category("Benchmark")]
    public class ViewPoolBenchmarks
    {
        private EntityManager _entityManager;
        private IContainer _container;
        private ViewRegistry _registry;
        private GameObject _prefab;

        [SetUp]
        public void SetUp()
        {
            _entityManager = new EntityManager();
            var builder = new ContainerBuilder();
            builder.RegisterFactory<IContainer>(_ => _container, Lifetime.Singleton);
            _container = builder.Build();
            _registry = new ViewRegistry(_entityManager, _container);

            // Create a prefab with EntityView
            _prefab = new GameObject("TestPrefab");
            _prefab.AddComponent<TestEntityView>();
        }

        [TearDown]
        public void TearDown()
        {
            _registry?.Dispose();
            _entityManager?.Dispose();
            _container?.Dispose();
            if (_prefab != null)
                UnityEngine.Object.DestroyImmediate(_prefab);
        }

        [Test]
        [TestCase(50)]
        [TestCase(100)]
        [TestCase(500)]
        public void ViewPool_Despawn_ByEntity_Scaling(int viewCount)
        {
            var pool = new ViewPool<TestEntityView>(
                _prefab, _container, _entityManager, _registry,
                initialSize: 0, maxSize: viewCount + 100);

            // Spawn all views
            var entities = new Entity[viewCount];
            for (int i = 0; i < viewCount; i++)
            {
                entities[i] = _entityManager.CreateEntity();
                pool.Spawn(entities[i]);
            }

            // Warmup
            for (int i = 0; i < Math.Min(10, viewCount); i++)
            {
                pool.Despawn(entities[i]);
                pool.Spawn(entities[i]);
            }

            // Benchmark despawn by entity. Each sample starts from the state the base measured
            // in: a new pool with every view spawned and the warm-up above done (reset, untimed),
            // so every sample pays the free stack's growth, as the single measured pass did.
            var r = Bench.Measure($"ViewPoolBenchmarks.ViewPool_Despawn_ByEntity_Scaling({viewCount})", () =>
            {
                for (int i = 0; i < viewCount; i++)
                {
                    pool.Despawn(entities[i]);
                }
            }, reset: () =>
            {
                pool.Dispose();
                pool = new ViewPool<TestEntityView>(
                    _prefab, _container, _entityManager, _registry,
                    initialSize: 0, maxSize: viewCount + 100);
                for (int i = 0; i < viewCount; i++) pool.Spawn(entities[i]);
                for (int i = 0; i < Math.Min(10, viewCount); i++)
                {
                    pool.Despawn(entities[i]);
                    pool.Spawn(entities[i]);
                }
            });

            double avgMicroseconds = r.MedianNs / 1000 / viewCount;

            UnityEngine.Debug.Log($"[ViewPool] Despawn by Entity ({viewCount} views):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgMicroseconds:F2}us per despawn");

            pool.Dispose();
        }

        [Test]
        public void ViewRegistry_Register_Unregister_Scaling()
        {
            const int viewCount = 500;

            var entities = new Entity[viewCount];
            var views = new TestEntityView[viewCount];

            for (int i = 0; i < viewCount; i++)
            {
                entities[i] = _entityManager.CreateEntity();
                var go = new GameObject($"View_{i}");
                views[i] = go.AddComponent<TestEntityView>();
            }

            // Each leg starts from the state the base measured it in (reset, untimed): register
            // into a new, empty registry, so every sample pays its dictionaries' growth;
            // unregister from a new registry holding every view.
            void FreshRegistry()
            {
                _registry.Dispose();
                _registry = new ViewRegistry(_entityManager, _container);
            }

            // Benchmark register
            var register = Bench.Measure("ViewPoolBenchmarks.ViewRegistry_Register_Unregister_Scaling/Register", () =>
            {
                for (int i = 0; i < viewCount; i++)
                {
                    _registry.Register(views[i], entities[i]);
                }
            }, reset: FreshRegistry);

            // Benchmark unregister
            var unregister = Bench.Measure("ViewPoolBenchmarks.ViewRegistry_Register_Unregister_Scaling/Unregister", () =>
            {
                for (int i = 0; i < viewCount; i++)
                {
                    _registry.Unregister(views[i]);
                }
            }, reset: () =>
            {
                FreshRegistry();
                for (int i = 0; i < viewCount; i++) _registry.Register(views[i], entities[i]);
            });

            double avgRegisterUs = register.MedianNs / 1000 / viewCount;
            double avgUnregisterUs = unregister.MedianNs / 1000 / viewCount;

            UnityEngine.Debug.Log($"[ViewRegistry] Scaling ({viewCount} views):");
            UnityEngine.Debug.Log($"  Register - Total: {register.MedianMs:F3}ms, Avg: {avgRegisterUs:F2}us");
            UnityEngine.Debug.Log($"  Unregister - Total: {unregister.MedianMs:F3}ms, Avg: {avgUnregisterUs:F2}us");

            // Cleanup
            foreach (var view in views)
            {
                if (view != null && view.gameObject != null)
                    UnityEngine.Object.DestroyImmediate(view.gameObject);
            }
        }

        private class TestEntityView : EntityView
        {
            protected override void OnBind() { }
        }
    }
}
