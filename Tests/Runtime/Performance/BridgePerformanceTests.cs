using NUnit.Framework;
using Strada.Core.Sync;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    [TestFixture]
    [Category("Performance")]
    public class BridgePerformanceTests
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
            _container = builder.Build();
            _registry = new ViewRegistry(_entityManager, _container);

            _prefab = new GameObject("BenchmarkPrefab");
            _prefab.AddComponent<BenchmarkView>();
        }

        [TearDown]
        public void TearDown()
        {
            _entityManager?.Dispose();
            _container?.Dispose();
            _registry?.Dispose();

            if (_prefab != null) Object.DestroyImmediate(_prefab);
        }

        [Test]
        public void Benchmark_ViewRegistry_1k_Registrations()
        {
            const int Count = 1000;
            var views = new BenchmarkView[Count];
            var entities = new Entity[Count];

            for (int i = 0; i < Count; i++)
            {
                var go = new GameObject($"View_{i}");
                views[i] = go.AddComponent<BenchmarkView>();
                entities[i] = _entityManager.CreateEntity();
            }

            // Each leg starts from the state the base measured it in (reset, untimed): Register
            // from a new, empty registry, so every sample pays its dictionaries' growth;
            // Unregister from a new registry holding every view.
            void FreshRegistry()
            {
                _registry.Dispose();
                _registry = new ViewRegistry(_entityManager, _container);
            }

            var register = Bench.Measure("BridgePerformanceTests.Benchmark_ViewRegistry_1k_Registrations/Register", () =>
            {
                for (int i = 0; i < Count; i++)
                {
                    _registry.Register(views[i], entities[i]);
                }
            }, reset: FreshRegistry);

            var lookup = Bench.Measure("BridgePerformanceTests.Benchmark_ViewRegistry_1k_Registrations/Lookup", () =>
            {
                for (int i = 0; i < Count; i++)
                {
                    var view = _registry.GetView(entities[i]);
                }
            });

            var unregister = Bench.Measure("BridgePerformanceTests.Benchmark_ViewRegistry_1k_Registrations/Unregister", () =>
            {
                for (int i = 0; i < Count; i++)
                {
                    _registry.Unregister(views[i]);
                }
            }, reset: () =>
            {
                FreshRegistry();
                for (int i = 0; i < Count; i++) _registry.Register(views[i], entities[i]);
            });

            double registerAvgNs = register.PerOpNs(Count);
            double lookupAvgNs = lookup.PerOpNs(Count);
            double unregisterAvgNs = unregister.PerOpNs(Count);

            UnityEngine.Debug.Log($"[Bridge BENCHMARK] ViewRegistry ({Count} views):");
            UnityEngine.Debug.Log($"  Register: {register.MedianMs:F3}ms total, {registerAvgNs:F0}ns avg");
            UnityEngine.Debug.Log($"  Lookup: {lookup.MedianMs:F3}ms total, {lookupAvgNs:F0}ns avg");
            UnityEngine.Debug.Log($"  Unregister: {unregister.MedianMs:F3}ms total, {unregisterAvgNs:F0}ns avg");

            for (int i = 0; i < Count; i++)
            {
                Object.DestroyImmediate(views[i].gameObject);
            }

            Assert.Less(register.MedianMs, 50, "Register too slow");
            Assert.Less(lookup.MedianMs, 10, "Lookup too slow");
        }

        [Test]
        public void Benchmark_ViewRegistry_SyncAll()
        {
            const int Count = 500;
            const int Iterations = 100;
            var views = new BenchmarkView[Count];
            var entities = new Entity[Count];

            for (int i = 0; i < Count; i++)
            {
                var go = new GameObject($"View_{i}");
                views[i] = go.AddComponent<BenchmarkView>();
                entities[i] = _entityManager.CreateEntity();
                _entityManager.AddComponent(entities[i], new TestSyncComponent { Value = i });
                views[i].Bind(_container, _entityManager, entities[i]);
                _registry.Register(views[i], entities[i]);
            }

            var r = Bench.Measure("BridgePerformanceTests.Benchmark_ViewRegistry_SyncAll", () =>
            {
                for (int iter = 0; iter < Iterations; iter++)
                {
                    _registry.SyncAll();
                }
            });

            double avgMs = r.MedianMs / Iterations;
            double avgPerViewNs = r.PerOpNs((long)Iterations * Count);

            UnityEngine.Debug.Log($"[Bridge BENCHMARK] ViewRegistry.SyncAll ({Count} views, {Iterations} syncs):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg per sync: {avgMs:F2}ms");
            UnityEngine.Debug.Log($"  Avg per view: {avgPerViewNs:F0}ns");

            for (int i = 0; i < Count; i++)
            {
                Object.DestroyImmediate(views[i].gameObject);
            }

            Assert.Less(avgMs, 5, "SyncAll too slow (Target: <5ms for 500 views)");
        }

        [Test]
        public void Benchmark_ViewPool_SpawnDespawn()
        {
            const int Cycles = 500;

            var poolRoot = new GameObject("PoolRoot").transform;
            var activeRoot = new GameObject("ActiveRoot").transform;

            var pool = new ViewPool<BenchmarkView>(
                _prefab, _container, _entityManager, _registry,
                poolRoot, activeRoot, initialSize: 100);

            var entities = new Entity[Cycles];
            for (int i = 0; i < Cycles; i++)
            {
                entities[i] = _entityManager.CreateEntity();
            }

            // Each leg starts from the state the base measured it in (reset, untimed). First Spawn
            // hits a fresh pool (100 prewarmed, the rest instantiated). Despawn runs on a fresh
            // pool right after its first spawn, so every sample pays the free stack's growth past
            // the prewarmed 100. Respawn takes every view back out of the pool.
            // A fresh pool gets fresh roots: ViewPool.Dispose destroys its views with
            // Object.Destroy, which waits for the end of a frame that never comes inside this
            // test, so on shared roots every disposed pool's views piled up under poolRoot
            // (10,000 children by Respawn) and each SetParent out of it cost ~7x the clean one.
            void FreshPool()
            {
                pool.Dispose();
                Object.DestroyImmediate(poolRoot.gameObject);
                Object.DestroyImmediate(activeRoot.gameObject);
                poolRoot = new GameObject("PoolRoot").transform;
                activeRoot = new GameObject("ActiveRoot").transform;
                pool = new ViewPool<BenchmarkView>(
                    _prefab, _container, _entityManager, _registry,
                    poolRoot, activeRoot, initialSize: 100);
            }

            var views = new BenchmarkView[Cycles];
            var spawn = Bench.Measure("BridgePerformanceTests.Benchmark_ViewPool_SpawnDespawn/FirstSpawn", () =>
            {
                for (int i = 0; i < Cycles; i++)
                {
                    views[i] = pool.Spawn(entities[i]);
                }
            }, reset: () =>
            {
                if (pool.ActiveCount > 0) FreshPool();
            });

            var despawn = Bench.Measure("BridgePerformanceTests.Benchmark_ViewPool_SpawnDespawn/Despawn", () =>
            {
                for (int i = 0; i < Cycles; i++)
                {
                    pool.Despawn(views[i]);
                }
            }, reset: () =>
            {
                FreshPool();
                for (int i = 0; i < Cycles; i++) views[i] = pool.Spawn(entities[i]);
            });

            var respawn = Bench.Measure("BridgePerformanceTests.Benchmark_ViewPool_SpawnDespawn/Respawn", () =>
            {
                for (int i = 0; i < Cycles; i++)
                {
                    views[i] = pool.Spawn(entities[i]);
                }
            }, reset: () =>
            {
                if (pool.ActiveCount > 0) for (int i = 0; i < Cycles; i++) pool.Despawn(views[i]);
            });

            double spawnAvgUs = spawn.PerOpNs(Cycles) / 1000.0;
            double despawnAvgUs = despawn.PerOpNs(Cycles) / 1000.0;
            double respawnAvgUs = respawn.PerOpNs(Cycles) / 1000.0;

            UnityEngine.Debug.Log($"[Bridge BENCHMARK] ViewPool Spawn/Despawn ({Cycles} cycles):");
            UnityEngine.Debug.Log($"  First Spawn: {spawn.MedianMs:F3}ms total, {spawnAvgUs:F2}μs avg");
            UnityEngine.Debug.Log($"  Despawn: {despawn.MedianMs:F3}ms total, {despawnAvgUs:F2}μs avg");
            UnityEngine.Debug.Log($"  Respawn (pooled): {respawn.MedianMs:F3}ms total, {respawnAvgUs:F2}μs avg");
            UnityEngine.Debug.Log($"  Speedup from pooling: {spawnAvgUs / respawnAvgUs:F1}x");

            pool.Dispose();
            Object.DestroyImmediate(poolRoot.gameObject);
            Object.DestroyImmediate(activeRoot.gameObject);

            Assert.Less(respawnAvgUs, spawnAvgUs, "Pooled spawn should be faster than fresh spawn");
        }

        [Test]
        public void Benchmark_EntityBinding_ComponentSync()
        {
            const int Iterations = 10000;

            var entity = _entityManager.CreateEntity();
            _entityManager.AddComponent(entity, new TestSyncComponent { Value = 0 });

            var binding = new ComponentBinding<TestSyncComponent>(_entityManager, entity);

            var set = Bench.Measure("BridgePerformanceTests.Benchmark_EntityBinding_ComponentSync/Set", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    binding.Value = new TestSyncComponent { Value = i };
                }
            });

            var sync = Bench.Measure("BridgePerformanceTests.Benchmark_EntityBinding_ComponentSync/Sync", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    _entityManager.SetComponent(entity, new TestSyncComponent { Value = i });
                    binding.Sync();
                }
            });

            double setAvgNs = set.PerOpNs(Iterations);
            double syncAvgNs = sync.PerOpNs(Iterations);

            UnityEngine.Debug.Log($"[Bridge BENCHMARK] ComponentBinding ({Iterations} operations):");
            UnityEngine.Debug.Log($"  Set: {set.MedianMs:F3}ms total, {setAvgNs:F0}ns avg");
            UnityEngine.Debug.Log($"  Sync: {sync.MedianMs:F3}ms total, {syncAvgNs:F0}ns avg");

            Assert.Less(set.MedianMs, 50, "Component binding set too slow");
        }

        [Test]
        public void Benchmark_ComputedProperty()
        {
            const int Iterations = 100000;

            var source1 = new ReactiveProperty<int>(0);
            var source2 = new ReactiveProperty<int>(0);
            var computed = ComputedProperty<int>.From(source1, source2, (a, b) => a + b);

            int readCount = 0;
            computed.Subscribe(_ => readCount++);

            // Every sample starts from source1 == 0 and a zero count (reset, untimed).
            var r = Bench.Measure("BridgePerformanceTests.Benchmark_ComputedProperty", () =>
            {
                for (int i = 0; i < Iterations; i++)
                {
                    source1.Value = i;
                }
            }, reset: () => { source1.Value = 0; readCount = 0; });

            double avgNs = r.PerOpNs(Iterations);

            UnityEngine.Debug.Log($"[Bridge BENCHMARK] ComputedProperty ({Iterations} source updates):");
            UnityEngine.Debug.Log($"  Total Time: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Avg: {avgNs:F0}ns per update");
            UnityEngine.Debug.Log($"  Notifications fired: {readCount}");

            Assert.Less(r.MedianMs, 100, "ComputedProperty too slow");
        }

        private struct TestSyncComponent : IComponent
        {
            public int Value;
        }

        private class BenchmarkView : EntityView
        {
            protected override void OnBind() { }
            protected override void OnUnbind() { }
        }
    }
}
