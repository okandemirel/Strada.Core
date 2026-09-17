using System.Collections.Generic;
using NUnit.Framework;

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

        [Test]
        public void Create_100k_TwoComponents()
        {
            var adapters = Adapters();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => { local.DestroyAll(); local.Create(Entities); }, () => local.Count));
                }
                CompBench.Run(Domain, "Create 100k entities with 2 components", Entities, candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void Iterate_MainThread_100k_x10()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities);
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => local.IterateMainThread(Frames), () => local.Checksum(), () => local.ResetPositions()));
                }
                CompBench.Run(Domain, "Iterate 2 components, main thread, 100k × 10 frames", (long)Entities * Frames, candidates);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void Iterate_Parallel_100k_x10()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities);
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => local.IterateParallel(ParallelFrames), () => local.Checksum(), () => local.ResetPositions()));
                }
                CompBench.Run(Domain, "Iterate 2 components, Burst parallel job, 100k × 50 frames (plain arrays: main thread)", (long)Entities * ParallelFrames, candidates);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void AddRemoveComponent_100k()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) a.Create(Entities);
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => local.AddRemoveTag(), () => local.Checksum()));
                }
                CompBench.Run(Domain, "Add + remove a tag component on 100k entities", (long)Entities * 2, candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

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
                    candidates.Add(new Candidate(a.Name, () => { local.Create(Entities); local.DestroyAll(); }, () => local.Count));
                }
                CompBench.Run(Domain, "Create + destroy 100k entities one by one", Entities, candidates, warmup: 1, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }
    }
}
