using System;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Unity.Collections;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    /// <summary>
    /// Faz 3: the batch structural changes against the per-entity loop they replace, on 100k
    /// entities, and a scope with its own registration against a scope over a parent
    /// registration. Medians (<see cref="Bench"/>), every sample from the same start state
    /// with a checksum that proves the work; timings are indicative only, and the only
    /// assertions are that a batch is not slower than the loop it replaces.
    /// </summary>
    [TestFixture]
    [Category("Performance")]
    public class BatchPerformanceTests
    {
        private struct Pos : IComponent { public float X, Y, Z; }
        private struct Tag : IComponent { }

        private const int N = 100_000;
        private const int Samples = 7;

        private EntityManager _em;
        private NativeArray<Entity> _entities;
        private NativeArray<Pos> _values;

        [SetUp]
        public void SetUp()
        {
            _em = new EntityManager();
            _entities = new NativeArray<Entity>(N, Allocator.Persistent);
            _values = new NativeArray<Pos>(N, Allocator.Persistent);
            for (int i = 0; i < N; i++) _values[i] = new Pos { X = i };
            _em.CreateEntities(_entities);
        }

        [TearDown]
        public void TearDown()
        {
            _em.Dispose();
            _entities.Dispose();
            _values.Dispose();
        }

        private int Tagged => _em.Store.TryGetStorage<Tag>()?.Count ?? 0;

        private void Report(string what, Bench.Result loop, Bench.Result batch, Bench.Result byComponent = default)
        {
            string third = byComponent.Samples > 0 ? $", by component {byComponent.PerOpNs(N):F1} ns/entity ({loop.MedianNs / byComponent.MedianNs:F1}x)" : "";
            UnityEngine.Debug.Log($"[Faz3] {what}, 100k: per-entity {loop.PerOpNs(N):F1} ns/entity, batch {batch.PerOpNs(N):F1} ns/entity ({loop.MedianNs / batch.MedianNs:F1}x){third}");
            Assert.Less(batch.MedianNs, loop.MedianNs, $"{what}: the batch is slower than the per-entity loop");
            if (byComponent.Samples > 0) Assert.Less(byComponent.MedianNs, loop.MedianNs, $"{what}: the by-component batch is slower than the per-entity loop");
        }

        [Test]
        public void Batch_AddTag_100k()
        {
            void Strip() => _em.RemoveComponentFromAll<Tag>();
            var loop = Bench.Measure("AddComponent<Tag> x100k, per entity", () => { for (int i = 0; i < N; i++) _em.AddComponent<Tag>(_entities[i]); },
                warmup: 1, samples: Samples, checksum: () => Tagged, expectedChecksum: N, reset: Strip);
            var batch = Bench.Measure("AddComponents<Tag>(100k handles)", () => _em.AddComponents<Tag>(_entities),
                warmup: 1, samples: Samples, checksum: () => Tagged, expectedChecksum: N, reset: Strip);
            var byComponent = Bench.Measure("AddComponentToAllWith<Pos, Tag> (100k)", () => _em.AddComponentToAllWith<Pos, Tag>(),
                warmup: 1, samples: Samples, checksum: () => Tagged, expectedChecksum: N, reset: () => { Strip(); _em.AddComponents(_entities, _values); });
            Report("add a tag", loop, batch, byComponent);
        }

        [Test]
        public void Batch_RemoveTag_100k()
        {
            void TagAll() => _em.AddComponents<Tag>(_entities);
            var loop = Bench.Measure("RemoveComponent<Tag> x100k, per entity", () => { for (int i = 0; i < N; i++) _em.RemoveComponent<Tag>(_entities[i]); },
                warmup: 1, samples: Samples, checksum: () => Tagged, expectedChecksum: 0, reset: TagAll);
            var batch = Bench.Measure("RemoveComponents<Tag>(100k handles)", () => _em.RemoveComponents<Tag>(_entities),
                warmup: 1, samples: Samples, checksum: () => Tagged, expectedChecksum: 0, reset: TagAll);
            var byComponent = Bench.Measure("RemoveComponentFromAll<Tag> (100k)", () => _em.RemoveComponentFromAll<Tag>(),
                warmup: 1, samples: Samples, checksum: () => Tagged, expectedChecksum: 0, reset: TagAll);
            Report("remove a tag", loop, batch, byComponent);
        }

        [Test]
        public void Batch_AddValues_100k()
        {
            long Sum() { long s = 0; for (int i = 0; i < N; i++) if (_em.HasComponent<Pos>(_entities[i])) s += (long)_em.GetComponent<Pos>(_entities[i]).X; return s; }
            long expected = (long)N * (N - 1) / 2;
            void Clear() => _em.RemoveComponentFromAll<Pos>();
            var loop = Bench.Measure("AddComponent(e, Pos) x100k, per entity", () => { for (int i = 0; i < N; i++) _em.AddComponent(_entities[i], _values[i]); },
                warmup: 1, samples: Samples, checksum: Sum, expectedChecksum: expected, reset: Clear);
            var batch = Bench.Measure("AddComponents(100k handles, 100k values)", () => _em.AddComponents(_entities, _values),
                warmup: 1, samples: Samples, checksum: Sum, expectedChecksum: expected, reset: Clear);
            Report("add a component with values", loop, batch);
        }

        [Test]
        public void Batch_Destroy_100k()
        {
            // Each entity holds Pos and Tag, so the destroy walks two storages.
            void Fill() { _em.CreateEntities(_entities); _em.AddComponents(_entities, _values); _em.AddComponents<Tag>(_entities); }
            void Reset() { _em.DestroyEntities(_entities); Fill(); }
            var loop = Bench.Measure("DestroyEntity x100k, per entity", () => { for (int i = 0; i < N; i++) _em.DestroyEntity(_entities[i]); },
                warmup: 1, samples: Samples, checksum: () => _em.EntityCount + Tagged, expectedChecksum: 0, reset: Reset);
            var batch = Bench.Measure("DestroyEntities(100k handles)", () => _em.DestroyEntities(_entities),
                warmup: 1, samples: Samples, checksum: () => _em.EntityCount + Tagged, expectedChecksum: 0, reset: Reset);
            var byComponent = Bench.Measure("DestroyAllWith<Tag> (100k)", () => _em.DestroyAllWith<Tag>(),
                warmup: 1, samples: Samples, checksum: () => _em.EntityCount + Tagged, expectedChecksum: 0, reset: Reset);
            Report("destroy", loop, batch, byComponent);
        }

        public sealed class ScopedDep
        {
            public static long Constructed;
            public readonly long Serial;
            public ScopedDep() { Serial = ++Constructed; }
        }

        [Test]
        public void Scope_OwnRegistration_AgainstParentRegistration_1k()
        {
            const int Ops = 1000;
            var parentBuilder = new ContainerBuilder();
            parentBuilder.Register<ScopedDep>(Lifetime.Scoped);
            using var parent = parentBuilder.Build();
            using var empty = new ContainerBuilder().Build();
            ScopedDep last = null;

            // Per sample, as the comparative suite's scope rows check: exactly one construction per
            // op, and every op's instance differs from the one before (one instance per scope).
            long startConstructed = 0, fresh = 0;
            void Reset() { startConstructed = ScopedDep.Constructed; fresh = 0; }
            long Checksum() => (ScopedDep.Constructed - startConstructed) * 1_000_003L + fresh;
            long expected = Ops * 1_000_003L + Ops;
            void Run(Func<ScopedDep> op)
            {
                long f = 0, prev = -1;
                for (int i = 0; i < Ops; i++) { last = op(); if (last.Serial != prev) f++; prev = last.Serial; }
                fresh = f;
            }

            var onParent = Bench.Measure("CreateScope() + resolve parent-registered scoped + dispose x1000",
                () => Run(() => { using (var s = parent.CreateScope()) return s.Resolve<ScopedDep>(); }),
                warmup: 3, samples: Samples, checksum: Checksum, expectedChecksum: expected, reset: Reset);
            var own = Bench.Measure("CreateScope(register) + resolve + dispose x1000",
                () => Run(() => { using (var s = empty.CreateScope(b => b.Register<ScopedDep>())) return s.Resolve<ScopedDep>(); }),
                warmup: 3, samples: Samples, checksum: Checksum, expectedChecksum: expected, reset: Reset);
            BenchmarkSink.Consume(last);
            UnityEngine.Debug.Log($"[Faz3] scope, 1k: parent-registered {onParent.PerOpNs(Ops):F1} ns/op, own registration {own.PerOpNs(Ops):F1} ns/op");
            Assert.Less(own.PerOpNs(Ops), 100_000, "sanity bound only");
        }
    }
}
