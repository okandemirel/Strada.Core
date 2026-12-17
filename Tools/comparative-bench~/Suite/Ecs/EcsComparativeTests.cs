using System;
using System.Collections.Generic;
using NUnit.Framework;
using Unity.Burst;

namespace Strada.ComparativeBench.Ecs
{
    [TestFixture]
    [Category("Comparative")]
    public class EcsComparativeTests
    {
        const string Domain = "ECS";
        const int Entities = 100_000;
        const int Frames = 10;
        const int ParallelFrames = 50;   // sub-millisecond bodies need more work per sample

        static IEcsAdapter[] Adapters() => new IEcsAdapter[] { new PlainArraysAdapter(), new StradaEcsAdapter(), new UnityEntitiesAdapter() };

        const string PerEntity = "per-entity on every ECS";
        const string FastestCreate = "fastest path per ECS (Unity Entities: batch create + bulk component copy; Strada: batch create with component value arrays)";
        const string FastestTag = "fastest path per ECS (Unity Entities: query batch; Strada: batch by component)";

        static readonly long Created = EcsState.Expected(Entities, 0);

        /// <summary>Untimed precondition: a Reset that did not restore the start state stops the run.</summary>
        /// <summary>
        /// Untimed precondition: a Reset that did not restore the start state stops the run. Reading
        /// the world-wide count, the position query and the tag query also materializes Unity's
        /// query caches before the timer starts.
        /// </summary>
        static void Require(IEcsAdapter a, int count, int tagged, string when)
        {
            int c = a.Count, p = a.PositionCount(), t = a.TaggedCount();
            if (c != count || p != count || t != tagged)
                throw new InvalidOperationException($"{a.Name}: after {when} expected {count} entities / {count} with position / {tagged} tagged, got {c} / {p} / {t}");
        }

        void CreateScenario(EcsPath path)
        {
            var adapters = Adapters();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    // Destroying what the previous sample built is the untimed Reset; the body only creates.
                    candidates.Add(new Candidate(a.Name, () => local.Create(Entities, path), () => local.State(),
                        () => { local.DestroyAll(EcsPath.Fastest); Require(local, 0, 0, "reset"); }));
                }
                CompBench.Run(Domain, $"Create 100k entities with 2 components, {(path == EcsPath.PerEntity ? PerEntity : FastestCreate)}", Entities, Created, candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void Create_100k_TwoComponents_PerEntity() => CreateScenario(EcsPath.PerEntity);

        [Test]
        public void Create_100k_TwoComponents_Fastest() => CreateScenario(EcsPath.Fastest);

        [Test]
        public void Iterate_MainThread_100k_x10()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities, EcsPath.PerEntity);   // untimed setup that keeps per-entity handles
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => local.IterateMainThread(Frames), () => local.State(), () => local.ResetPositions()));
                }
                CompBench.Run(Domain, "Iterate 2 components, main thread, managed (no Burst either side), 100k × 10 frames", (long)Entities * Frames, EcsState.Expected(Entities, Frames), candidates);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void Iterate_Parallel_100k_x10()
        {
            // Burst compiles in the background in the Editor unless told otherwise. Force
            // synchronous compilation for this row (Strada's generic job wrapper lives in the
            // package, so the attribute on our job struct alone cannot reach it), and do not
            // publish a Burst claim when Burst is off.
            bool wasSync = BurstCompiler.Options.EnableBurstCompileSynchronously;
            BurstCompiler.Options.EnableBurstCompileSynchronously = true;
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities, EcsPath.PerEntity);   // untimed setup that keeps per-entity handles
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => local.IterateParallel(ParallelFrames), () => local.State(), () => local.ResetPositions()));
                }
                string label = BurstCompiler.IsEnabled
                    ? "Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread)"
                    : "Iterate 2 components, parallel job with BURST DISABLED in this run (not a Burst result), 100k × 50 frames (plain arrays: main thread)";
                CompBench.Run(Domain, label, (long)Entities * ParallelFrames, EcsState.Expected(Entities, ParallelFrames), candidates);
            }
            finally
            {
                foreach (var a in adapters) a.Dispose();
                BurstCompiler.Options.EnableBurstCompileSynchronously = wasSync;
            }
        }

        void TagScenario(EcsPath path, bool add)
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities, EcsPath.PerEntity);   // untimed setup that keeps per-entity handles
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    // Add row: Reset strips the tag, the body adds it, the checksum counts tagged entities.
                    // Remove row: Reset adds the tag, the body strips it, the checksum counts untagged ones.
                    // Either way a body that does nothing reads 0, not 100k. Reset also checks its own
                    // result before the timer starts, which materializes Unity's query caches untimed.
                    candidates.Add(add
                        ? new Candidate(a.Name, () => local.AddTagAll(path), () => CompBench.Mix(local.TaggedCount(), local.State()),
                            () => { local.RemoveTagAll(EcsPath.Fastest); Require(local, Entities, 0, "reset"); })
                        : new Candidate(a.Name, () => local.RemoveTagAll(path), () => CompBench.Mix(local.Count - local.TaggedCount(), local.State()),
                            () => { local.AddTagAll(EcsPath.Fastest); Require(local, Entities, Entities, "reset"); }));
                }
                CompBench.Run(Domain, $"{(add ? "Add" : "Remove")} a zero-size tag component on 100k entities, {(path == EcsPath.PerEntity ? PerEntity : FastestTag)}",
                    Entities, CompBench.Mix(Entities, Created), candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void AddTag_100k_PerEntity() => TagScenario(EcsPath.PerEntity, add: true);

        [Test]
        public void AddTag_100k_Fastest() => TagScenario(EcsPath.Fastest, add: true);

        /// <summary>
        /// The fastest add after the source's membership changed: before every sample (untimed) each
        /// candidate destroys one entity that holds the position, creates a replacement with the same
        /// position and velocity, per entity, and then strips the tag the fastest way. So every timed
        /// add meets a source whose membership changed since the last batch, which the other fastest
        /// add row never does. The replaced slot moves each sample, in the same sequence for every
        /// candidate. The checksum adds the tag's holders as the ECS stores them, live or not, to the
        /// tagged live count: both must be exactly the 100k live position holders.
        /// </summary>
        [Test]
        public void AddTag_100k_Fastest_Cold()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities, EcsPath.PerEntity);   // untimed setup that keeps per-entity handles
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    int replaced = 0;
                    candidates.Add(new Candidate(a.Name, () => local.AddTagAll(EcsPath.Fastest),
                        () => CompBench.Mix(local.TaggedCount(), local.TagHolders(), local.State()),
                        () =>
                        {
                            local.ReplaceOne((int)(replaced++ * 7919L % Entities));
                            local.RemoveTagAll(EcsPath.Fastest);
                            Require(local, Entities, 0, "reset");
                            if (local.TagHolders() != 0) throw new InvalidOperationException($"{local.Name}: after reset {local.TagHolders()} tag holders remain");
                        }));
                }
                CompBench.Run(Domain, $"Add a zero-size tag component on 100k entities, {FastestTag}, after the source's membership changed (one holder destroyed and re-created per entity)",
                    Entities, CompBench.Mix(Entities, Entities, Created), candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void RemoveTag_100k_PerEntity() => TagScenario(EcsPath.PerEntity, add: false);

        [Test]
        public void RemoveTag_100k_Fastest() => TagScenario(EcsPath.Fastest, add: false);

        [Test]
        public void Destroy_100k()
        {
            var adapters = Adapters();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    long created = 0;
                    // Create and destroy are timed separately and summed; between them, untimed, the
                    // full created state is read. Afterwards no entity may remain.
                    candidates.Add(new Candidate(a.Name,
                        () => local.Create(Entities, EcsPath.PerEntity),
                        () => CompBench.Mix(created, local.Count),
                        () => { local.DestroyAll(EcsPath.Fastest); Require(local, 0, 0, "reset"); created = 0; },
                        between: () => created = local.State(),
                        body2: () => local.DestroyAll(EcsPath.PerEntity)));
                }
                CompBench.Run(Domain, "Create + destroy 100k entities, per-entity on every ECS", Entities, CompBench.Mix(Created, 0), candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }
    }
}
