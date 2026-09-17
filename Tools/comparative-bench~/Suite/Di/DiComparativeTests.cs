using System;
using System.Collections.Generic;
using NUnit.Framework;

namespace Strada.ComparativeBench.Di
{
    [TestFixture]
    [Category("Comparative")]
    public class DiComparativeTests
    {
        const string Domain = "Dependency injection";
        const int TransientOps = 10_000;
        const int SingletonOps = 100_000;
        const int ScopeOps = 1_000;

        static IDiAdapter[] Adapters() => new IDiAdapter[] { new ManualAdapter(), new StradaAdapter(), new VContainerAdapter(), new ReflexAdapter(), new ZenjectAdapter() };

        static void Prepare(IDiAdapter a, string scenario)
        {
            switch (scenario)
            {
                case "transient": a.BuildTransientChain(); break;
                case "singleton": a.BuildSingletonChain(); break;
                case "scoped":
                    switch (a) { case StradaAdapter s: s.PrepareScoped(); break; case VContainerAdapter v: v.PrepareScoped(); break; case ReflexAdapter r: r.PrepareScoped(); break; case ZenjectAdapter z: z.PrepareScoped(); break; }
                    break;
            }
        }

        [Test]
        public void TransientChain_10k()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) { Prepare(a, "transient"); Assert.That(((ServiceA)a.ResolveA()).B.C.D.Value, Is.EqualTo(4), a.Name); }
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => { for (int i = 0; i < TransientOps; i++) CompBench.Sink = local.ResolveA(); }, () => ((ServiceA)local.ResolveA()).B.C.D.Value));
                }
                var rows = CompBench.Run(Domain, "Transient resolve, 4-level chain (4 objects)", TransientOps, candidates);
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => CompBench.Sink = a.ResolveA()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void SingletonResolve_100k()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) { Prepare(a, "singleton"); Assert.That(ReferenceEquals(a.ResolveA(), a.ResolveA()), Is.True, a.Name); }
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => { for (int i = 0; i < SingletonOps; i++) CompBench.Sink = local.ResolveA(); }, () => ((ServiceA)local.ResolveA()).B.C.D.Value));
                }
                var rows = CompBench.Run(Domain, "Singleton resolve (cached instance)", SingletonOps, candidates);
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => CompBench.Sink = a.ResolveA()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void ContainerBuild_100Types()
        {
            var adapters = Adapters();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => local.BuildHundred()));
                }
                CompBench.Run(Domain, "Container build, 100 transient registrations (+ first resolve not included)", 1, candidates, warmup: 2, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void ContainerBuild_100Types_ThenResolveEachOnce()
        {
            // Build cost alone rewards a container that defers all its work to the first
            // resolve; this pays that bill too.
            var adapters = Adapters();
            var types = ManyTypes.Hundred();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => { local.BuildHundred(); foreach (var t in types) CompBench.Sink = local.ResolveType(t); }));
                }
                CompBench.Run(Domain, "Container build, 100 types + cold resolve of each", 100, candidates, warmup: 2, samples: 5);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void ScopeCreateResolveDispose_1k()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) { Prepare(a, "scoped"); Assert.That(a.ScopeResolveDispose(), Is.EqualTo(1), a.Name); }
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    candidates.Add(new Candidate(a.Name, () => { long sum = 0; for (int i = 0; i < ScopeOps; i++) sum += local.ScopeResolveDispose(); CompBench.SinkValue = sum; }));
                }
                CompBench.Run(Domain, "Child scope: create + scoped resolve + dispose", ScopeOps, candidates);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }
    }
}
