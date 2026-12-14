using System;
using System.Diagnostics;
using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Query;
using Strada.Core.Sync;
using Strada.Core.Tests.Tests.Runtime.Allocation;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    /// <summary>
    /// Timings for the Faz 2 hot paths: mediator bindings, AllViews after a membership change,
    /// the documented capturing-lambda query against the state-carrying form, DestroyEntity
    /// while an unrelated job runs, and scopes in a container with many registrations. Each
    /// reports a median (<see cref="Bench"/>); the asserts are loose sanity bounds only.
    /// </summary>
    [TestFixture]
    [Category("Performance")]
    public class HotPathPerformanceTests
    {
        private struct Hp : IComponent { public float Current, Max, Shield; }
        private struct Pos : IComponent { public float X, Y; }
        private struct Vel : IComponent { public float X, Y; }
        private struct Tag : IComponent { public int V; }

        private sealed class PlainView : EntityView { protected override void OnBind() { } }

        [Test]
        public void HotPath_MediatorBindings_Sync_Unchanged()
        {
            const int Mediators = 500;
            using var em = new EntityManager();
            var bindings = new IComponentBinding[Mediators * 3];
            var ents = new Entity[Mediators];
            for (int i = 0; i < Mediators; i++)
            {
                var e = ents[i] = em.CreateEntity();
                em.AddComponent(e, new Hp { Current = i, Max = 100, Shield = 5 });
                bindings[i * 3] = new ComponentBinding<Hp, float>(em, e, c => c.Current, _ => { });
                bindings[i * 3 + 1] = new ComponentBinding<Hp, float>(em, e, c => c.Max, _ => { });
                bindings[i * 3 + 2] = new ComponentBinding<Hp, float>(em, e, c => c.Shield, _ => { });
            }
            var r = Bench.Measure("ComponentBinding<Hp,float>.Sync x1500 (unchanged)", () =>
            {
                for (int i = 0; i < bindings.Length; i++) bindings[i].Sync();
            }, warmup: 5, samples: 15);
            UnityEngine.Debug.Log($"[Faz2] mediator binding sync: {r.PerOpNs(bindings.Length):F1} ns/binding");

            var autos = new AutoSyncBinding<Hp>[Mediators];
            for (int i = 0; i < Mediators; i++) autos[i] = new AutoSyncBinding<Hp>(em, ents[i], _ => { });
            var r2 = Bench.Measure("AutoSyncBinding<Hp>.Sync x500 (unchanged)", () =>
            {
                for (int i = 0; i < autos.Length; i++) autos[i].Sync();
            }, warmup: 5, samples: 15);
            UnityEngine.Debug.Log($"[Faz2] auto binding sync: {r2.PerOpNs(autos.Length):F1} ns/binding");
            Assert.Less(r.PerOpNs(bindings.Length), 100_000);
        }

        [Test]
        public void HotPath_ViewRegistry_OneSpawnPerFrame_ForceSyncAll()
        {
            const int Count = 2000;
            using var em = new EntityManager();
            var registry = new ViewRegistry(em, null);
            var objects = new GameObject[Count];
            var views = new PlainView[Count];
            var entities = new Entity[Count];
            try
            {
                for (int i = 0; i < Count; i++)
                {
                    objects[i] = new GameObject("V" + i);
                    views[i] = objects[i].AddComponent<PlainView>();
                    entities[i] = em.CreateEntity();
                    registry.Register(views[i], entities[i]);
                }
                int k = 0;
                var r = Bench.Measure("ViewRegistry: 1 unregister+register then ForceSyncAll, 2000 views, x100 frames", () =>
                {
                    for (int f = 0; f < 100; f++)
                    {
                        int j = k++ % Count;
                        registry.Unregister(views[j]);
                        registry.Register(views[j], entities[j]);
                        registry.ForceSyncAll();
                    }
                }, warmup: 3, samples: 11);
                UnityEngine.Debug.Log($"[Faz2] view registry frame: {r.PerOpNs(100) / 1000.0:F2} us/frame");
            }
            finally
            {
                registry.Dispose();
                foreach (var go in objects) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            }
        }

        [Test]
        public void HotPath_ForEach_CapturingLambda_vs_StateOverload()
        {
            const int N = 10_000;
            using var em = new EntityManager();
            for (int i = 0; i < N; i++)
            {
                var e = em.CreateEntity();
                em.AddComponent(e, new Pos());
                em.AddComponent(e, new Vel { X = 1, Y = 1 });
            }
            float dt = 0.016f;
            // The documented form: captures dt, so each call allocates a closure and a delegate.
            var capture = Bench.Measure("ForEach<Pos,Vel> capturing lambda, 10k entities x20", () =>
            {
                for (int f = 0; f < 20; f++)
                    em.ForEach((int e, ref Pos p, ref Vel v) => { p.X += v.X * dt; p.Y += v.Y * dt; });
            }, warmup: 5, samples: 15);
            UnityEngine.Debug.Log($"[Faz2] ForEach capturing: {capture.PerOpNs(20 * N):F2} ns/entity");
            HotPathStateForEach.Run(em, N);
        }

        private struct SpinJob : IJob
        {
            public NativeArray<float> Data;
            public void Execute()
            {
                for (int r = 0; r < 40; r++)
                    for (int i = 0; i < Data.Length; i++) Data[i] = Data[i] * 0.999f + 1f;
            }
        }

        [Test]
        public void HotPath_DestroyEntity_WhileAnUnrelatedJobRuns()
        {
            const int Destroys = 100;
            using var em = new EntityManager();
            var mover = em.CreateEntity();
            em.AddComponent(mover, new Pos());
            var moving = em.Store.GetOrCreateStorage<Pos>();
            var data = new NativeArray<float>(200_000, Allocator.Persistent);
            var victims = new Entity[Destroys];
            var samples = new double[11];
            try
            {
                for (int s = -3; s < samples.Length; s++)
                {
                    for (int i = 0; i < Destroys; i++)
                    {
                        victims[i] = em.CreateEntity();
                        em.AddComponent(victims[i], new Tag { V = i });
                    }
                    var handle = new SpinJob { Data = data }.Schedule();
                    moving.AddDependency(handle);
                    long start = Stopwatch.GetTimestamp();
                    for (int i = 0; i < Destroys; i++) em.DestroyEntity(victims[i]);
                    double ns = Bench.TicksToNs(Stopwatch.GetTimestamp() - start);
                    moving.CompletePendingJobs();
                    if (s >= 0) samples[s] = ns;
                }
            }
            finally
            {
                moving.CompletePendingJobs();
                data.Dispose();
            }
            Array.Sort(samples);
            double median = samples[samples.Length / 2];
            UnityEngine.Debug.Log($"[Bench] DestroyEntity x{Destroys} while a job runs on another storage: median {median / 1e6:F3} ms (min {samples[0] / 1e6:F3}, max {samples[samples.Length - 1] / 1e6:F3}, n={samples.Length})");
            UnityEngine.Debug.Log($"[Faz2] destroy with unrelated job: {median / Destroys:F0} ns/destroy");
        }

        private sealed class S1 { }
        private sealed class S2 { }
        private sealed class S3 { }

        [Test]
        public void HotPath_Scope_CreateResolveDispose_200Registrations()
        {
            var builder = AllocationRegressionTests.WideBuilder(200);
            builder.Register<S1>(Lifetime.Scoped);
            builder.Register<S2>(Lifetime.Scoped);
            builder.Register<S3>(Lifetime.Scoped);
            using var container = builder.Build();
            const int Cycles = 1000;
            var r = Bench.Measure("Scope create + 3 scoped resolves + dispose, 203 registrations, x1000", () =>
            {
                for (int i = 0; i < Cycles; i++)
                {
                    using var scope = container.CreateScope();
                    BenchmarkSink.Consume(scope.Resolve<S1>());
                    BenchmarkSink.Consume(scope.Resolve<S2>());
                    BenchmarkSink.Consume(scope.Resolve<S3>());
                }
            }, warmup: 3, samples: 15);
            UnityEngine.Debug.Log($"[Faz2] wide scope cycle: {r.PerOpNs(Cycles):F0} ns/cycle");

            var narrowBuilder = new ContainerBuilder();
            narrowBuilder.Register<S1>(Lifetime.Scoped);
            using var narrow = narrowBuilder.Build();
            var r2 = Bench.Measure("Scope create + 1 scoped resolve + dispose, 1 registration, x1000", () =>
            {
                for (int i = 0; i < Cycles; i++)
                {
                    using var scope = narrow.CreateScope();
                    BenchmarkSink.Consume(scope.Resolve<S1>());
                }
            }, warmup: 3, samples: 15);
            UnityEngine.Debug.Log($"[Faz2] narrow scope cycle: {r2.PerOpNs(Cycles):F0} ns/cycle");
        }
    }

    /// <summary>The state-carrying form of the same update (Faz 2, item 2.3).</summary>
    internal static class HotPathStateForEach
    {
        private struct Step { public float Dt; }
        private struct Pos : IComponent { public float X, Y; }
        private struct Vel : IComponent { public float X, Y; }

        public static void Run(EntityManager em, int n)
        {
            for (int i = 0; i < n; i++)
            {
                var e = em.CreateEntity();
                em.AddComponent(e, new Pos());
                em.AddComponent(e, new Vel { X = 1, Y = 1 });
            }
            var step = new Step { Dt = 0.016f };
            var r = Bench.Measure("ForEach<Pos,Vel> state-carrying static lambda, 10k entities x20", () =>
            {
                for (int f = 0; f < 20; f++)
                    em.ForEach(ref step, static (ref Step s, int e, ref Pos p, ref Vel v) => { p.X += v.X * s.Dt; p.Y += v.Y * s.Dt; });
            }, warmup: 5, samples: 15);
            UnityEngine.Debug.Log($"[Faz2] ForEach state: {r.PerOpNs(20 * n):F2} ns/entity");
        }
    }
}
