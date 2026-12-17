using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Strada.Core.ECS.Query;
using Unity.Burst;
using Unity.Collections;

namespace Strada.Core.Tests.Tests.Runtime.Performance
{
    public struct JBenchPosition : IComponent { public float X, Y, Z; }
    public struct JBenchVelocity : IComponent { public float Vx, Vy, Vz; }
    public struct JBenchHealth : IComponent { public float Current, Max; }

    [BurstCompile]
    public struct JBenchMoveJob : IJobComponent<JBenchPosition, JBenchVelocity>
    {
        public float DeltaTime;

        [BurstCompile]
        public void Execute(int entity, ref JBenchPosition p, ref JBenchVelocity v)
        {
            p.X += v.Vx * DeltaTime;
            p.Y += v.Vy * DeltaTime;
            p.Z += v.Vz * DeltaTime;
        }
    }

    [TestFixture]
    [Category("Performance")]
    public class JobSystemPerformanceTests
    {
        private EntityManager _entityManager;

        [SetUp]
        public void SetUp()
        {
            _entityManager = new EntityManager();
        }

        [TearDown]
        public void TearDown()
        {
            _entityManager?.Dispose();
        }

        [Test]
        public void Benchmark_100k_ParallelVsSequential_TargetSpeedup()
        {
            const int EntityCount = 100_000;
            const int Frames = 10;

            for (int i = 0; i < EntityCount; i++)
            {
                var entity = _entityManager.CreateEntity();
                _entityManager.AddComponent(entity, new JBenchPosition { X = i, Y = i, Z = i });
                _entityManager.AddComponent(entity, new JBenchVelocity { Vx = 1, Vy = 2, Vz = 3 });
            }

            // Same work, same warm-up, median of several samples, and a checksum of the
            // positions after each sample so neither leg can be optimised away. The cold
            // sequential leg used to be compared with a warmed parallel leg in integer
            // milliseconds (QA-02).
            // dt = 1 with integer velocities keeps every position exactly representable, so
            // the checksum is an exact known number: X = i + Frames for every entity after a
            // sample that started from X = i. Both legs start every sample from that state.
            var job = new JBenchMoveJob { DeltaTime = 1f };
            long Checksum()
            {
                double sum = 0;
                _entityManager.ForEach<JBenchPosition>((int e, ref JBenchPosition p) => sum += p.X);
                return (long)sum;
            }
            void Reset() => _entityManager.ForEach<JBenchPosition>((int e, ref JBenchPosition p) => { p.X = e; p.Y = e; p.Z = e; });
            long expected = 0;
            _entityManager.ForEach<JBenchPosition>((int e, ref JBenchPosition p) => expected += e + Frames);

            var sequential = Bench.Measure("JobSystemPerformanceTests.Benchmark_100k_ParallelVsSequential_TargetSpeedup/Sequential", () =>
            {
                for (int frame = 0; frame < Frames; frame++)
                {
                    _entityManager.ForEach<JBenchPosition, JBenchVelocity>((int e, ref JBenchPosition p, ref JBenchVelocity v) =>
                    {
                        p.X += v.Vx * 1f;
                        p.Y += v.Vy * 1f;
                        p.Z += v.Vz * 1f;
                    });
                }
            }, checksum: Checksum, expectedChecksum: expected, reset: Reset);

            var parallel = Bench.Measure("JobSystemPerformanceTests.Benchmark_100k_ParallelVsSequential_TargetSpeedup/Parallel", () =>
            {
                for (int frame = 0; frame < Frames; frame++)
                    _entityManager.RunParallel<JBenchMoveJob, JBenchPosition, JBenchVelocity>(job);
            }, checksum: Checksum, expectedChecksum: expected, reset: Reset);

            Assert.Greater(parallel.MedianNs, 0.0, "the parallel leg produced no measurable time");
            double speedup = sequential.MedianNs / parallel.MedianNs;

            UnityEngine.Debug.Log($"[JOB SYSTEM] 100k entities, {Frames} frames (medians):");
            UnityEngine.Debug.Log($"  Sequential: {sequential.MedianMs:F2}ms ({sequential.PerOpNs((long)Frames * EntityCount):F1}ns/entity/frame)");
            UnityEngine.Debug.Log($"  Parallel:   {parallel.MedianMs:F2}ms ({parallel.PerOpNs((long)Frames * EntityCount):F1}ns/entity/frame)");
            UnityEngine.Debug.Log($"  Speedup:    {speedup:F1}x");

            Assert.Greater(speedup, 1.5, "Parallel should be at least 1.5x faster");
        }

        [Test]
        public void Benchmark_EntityCommandBuffer_10k_Commands()
        {
            ComponentPlayback.EnsureHandler<JBenchPosition>();

            var r = Bench.Measure("JobSystemPerformanceTests.Benchmark_EntityCommandBuffer_10k_Commands", () =>
            {
                for (int iter = 0; iter < 10; iter++)
                {
                    var ecb = new EntityCommandBuffer(Allocator.TempJob, 64 * 1024);

                    for (int i = 0; i < 10_000; i++)
                    {
                        int entityIdx = ecb.CreateEntity();
                        ecb.AddComponent(entityIdx, new JBenchPosition { X = i, Y = i, Z = i });
                    }

                    ecb.Playback(_entityManager);
                    ecb.Dispose();
                }
            },
                // Every sample plays back into a new, empty manager, as the single run did on the
                // one SetUp made: Clear() would keep the storage the previous sample grew (untimed).
                reset: () => { _entityManager.Dispose(); _entityManager = new EntityManager(); });

            double msPerIteration = r.MedianMs / 10.0;
            double nsPerCommand = r.MedianNs / 10 / 20_000;

            UnityEngine.Debug.Log($"[ECB] 10k create+add commands x 10 iterations:");
            UnityEngine.Debug.Log($"  Total: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Per iteration: {msPerIteration:F2}ms");
            UnityEngine.Debug.Log($"  Per command: {nsPerCommand:F0}ns");

            Assert.Less(msPerIteration, 50, "ECB playback should be under 50ms for 20k commands");

            _entityManager.Clear();
        }

        [Test]
        public void Benchmark_EntityCommandBuffer_Recording_Performance()
        {
            // A fresh buffer per sample (untimed), so every sample pays the buffer growth the
            // single run used to pay.
            var ecb = default(EntityCommandBuffer);

            var r = Bench.Measure("JobSystemPerformanceTests.Benchmark_EntityCommandBuffer_Recording_Performance", () =>
            {
                for (int i = 0; i < 100_000; i++)
                {
                    ecb.CreateEntity();
                }
            }, reset: () =>
            {
                if (ecb.IsCreated) ecb.Dispose();
                ecb = new EntityCommandBuffer(Allocator.TempJob, 256 * 1024);
            });

            double nsPerCreate = r.PerOpNs(100_000);

            UnityEngine.Debug.Log($"[ECB Recording] 100k CreateEntity commands:");
            UnityEngine.Debug.Log($"  Total: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Per command: {nsPerCreate:F0}ns");

            Assert.Less(nsPerCreate, 500, "ECB recording should be under 500ns/command");

            ecb.Dispose();
        }

        [Test]
        public void Benchmark_JobChaining_100k()
        {
            const int EntityCount = 100_000;

            for (int i = 0; i < EntityCount; i++)
            {
                var entity = _entityManager.CreateEntity();
                _entityManager.AddComponent(entity, new JBenchPosition { X = i, Y = i, Z = i });
                _entityManager.AddComponent(entity, new JBenchVelocity { Vx = 1, Vy = 2, Vz = 3 });
            }

            var moveJob = new JBenchMoveJob { DeltaTime = 0.016f };

            _entityManager.ScheduleParallel<JBenchMoveJob, JBenchPosition, JBenchVelocity>(moveJob).Complete();

            var r = Bench.Measure("JobSystemPerformanceTests.Benchmark_JobChaining_100k", () =>
            {
                for (int frame = 0; frame < 10; frame++)
                {
                    var h1 = _entityManager.ScheduleParallel<JBenchMoveJob, JBenchPosition, JBenchVelocity>(moveJob);
                    var h2 = _entityManager.ScheduleParallel<JBenchMoveJob, JBenchPosition, JBenchVelocity>(moveJob, dependency: h1);
                    var h3 = _entityManager.ScheduleParallel<JBenchMoveJob, JBenchPosition, JBenchVelocity>(moveJob, dependency: h2);
                    h3.Complete();
                }
            });

            double msPerFrame = r.MedianMs / 10.0;
            UnityEngine.Debug.Log($"[JOB CHAINING] 3 chained jobs x 10 frames ({EntityCount} entities):");
            UnityEngine.Debug.Log($"  Total: {r.MedianMs:F3}ms");
            UnityEngine.Debug.Log($"  Per frame: {msPerFrame:F2}ms");

            Assert.Less(msPerFrame, 20, "3 chained jobs should complete in under 20ms per frame");
        }
    }
}
