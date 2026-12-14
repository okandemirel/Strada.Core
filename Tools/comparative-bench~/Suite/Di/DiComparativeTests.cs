using System;
using System.Collections.Generic;
using System.Linq;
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
        const int ChainValue = 4;   // ServiceD.Value, reached through A.B.C.D

        static IDiAdapter[] Adapters() => new IDiAdapter[] { new ManualAdapter(), new StradaAdapter(), new VContainerAdapter(), new ReflexAdapter(), new ZenjectAdapter() };

        static void Prepare(IDiAdapter a, string scenario)
        {
            switch (scenario)
            {
                case "transient": a.BuildTransientChain(); break;
                case "singleton": a.BuildSingletonChain(); break;
            }
        }

        /// <summary>Untimed: how many of the hundred registrations resolve to exactly their own type.</summary>
        static long ExactHundred(IDiAdapter a)
        {
            long n = 0;
            foreach (var t in ManyTypes.Hundred()) { var o = a.ResolveType(t); if (o != null && o.GetType() == t) n++; }
            return n;
        }

        /// <summary>
        /// The resolve rows fold three things from the TIMED resolutions: how many ops ran, the
        /// sum of A.B.C.D.Value, and how many times the instance changed from the previous op.
        /// Transient: every op is a new instance. Singleton: the instance changes once.
        /// </summary>
        static List<Candidate> ResolveCandidates(IDiAdapter[] adapters, int ops)
        {
            var candidates = new List<Candidate>();
            foreach (var a in adapters)
            {
                var local = a;
                long count = 0, sum = 0, changes = 0;
                candidates.Add(new Candidate(a.Name,
                    () =>
                    {
                        long n = 0, s = 0, ch = 0; object prev = null;
                        for (int i = 0; i < ops; i++)
                        {
                            var x = (ServiceA)local.ResolveA();
                            s += x.B.C.D.Value; n++;
                            if (!ReferenceEquals(x, prev)) ch++;
                            prev = x;
                        }
                        CompBench.Sink = prev; count = n; sum = s; changes = ch;
                    },
                    () => CompBench.Mix(count, sum, changes),
                    () => { count = 0; sum = 0; changes = 0; }));
            }
            return candidates;
        }

        [Test]
        public void TransientChain_10k()
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) { Prepare(a, "transient"); Assert.That(((ServiceA)a.ResolveA()).B.C.D.Value, Is.EqualTo(ChainValue), a.Name); }
                var rows = CompBench.Run(Domain, "Transient resolve, 4-level chain (4 objects)", TransientOps,
                    CompBench.Mix(TransientOps, (long)TransientOps * ChainValue, TransientOps), ResolveCandidates(adapters, TransientOps));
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
                var rows = CompBench.Run(Domain, "Singleton resolve (cached instance)", SingletonOps,
                    CompBench.Mix(SingletonOps, (long)SingletonOps * ChainValue, 1), ResolveCandidates(adapters, SingletonOps));
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => CompBench.Sink = a.ResolveA()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        void BuildScenario(bool stradaValidates, string label)
        {
            var adapters = Adapters();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    if (a is StradaAdapter strada) strada.ValidateOnBuild = stradaValidates;
                    var local = a;
                    // Releasing the previous container is the untimed Reset, for every adapter alike.
                    // The untimed checksum resolves all hundred registrations and checks their exact types.
                    candidates.Add(new Candidate(a.Name, () => local.BuildHundred(), () => ExactHundred(local), () => local.ReleaseContainer()));
                }
                var rows = CompBench.Run(Domain, label, 1, 100, candidates, warmup: 2, samples: 5);
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => a.BuildHundred(), () => a.ReleaseContainer()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        // Strada validates the graph at Build() in the Editor and in Development builds
        // (ValidateOnBuild, decision 1A) and skips it in a release player. Both rows are
        // published; the competitors build the same way in both.
        [Test]
        public void ContainerBuild_100Types() =>
            BuildScenario(true, "Container build, 100 transient registrations (+ first resolve not included); Strada validated (ValidateOnBuild on: Editor/Development default)");

        [Test]
        public void ContainerBuild_100Types_Release() =>
            BuildScenario(false, "Container build, release (no validation): 100 transient registrations (+ first resolve not included); Strada ValidateOnBuild off (release-player default)");

        [Test]
        public void ContainerBuild_100Types_ThenResolveEachOnce()
        {
            // Build cost alone rewards a container that defers all its work to the first
            // resolve; this pays that bill too.
            var adapters = Adapters();
            var types = ManyTypes.Hundred();
            Assert.That(types.Distinct().Count(), Is.EqualTo(100));
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    long exact = 0;
                    // Counts timed resolutions whose result is exactly the requested type; the
                    // hundred types are distinct, so 100 means 100 distinct exact types.
                    candidates.Add(new Candidate(a.Name,
                        () => { long n = 0; local.BuildHundred(); foreach (var t in types) { var o = local.ResolveType(t); CompBench.Sink = o; if (o != null && o.GetType() == t) n++; } exact = n; },
                        () => exact,
                        () => { local.ReleaseContainer(); exact = 0; }));
                }
                var rows = CompBench.Run(Domain, "Container build, 100 types + cold resolve of each", 100, 100, candidates, warmup: 2, samples: 5);
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => { a.BuildHundred(); foreach (var t in types) CompBench.Sink = a.ResolveType(t); }, () => a.ReleaseContainer()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        /// <summary>
        /// Scope rows fold the ScopedDep constructions during the body and how many ops returned
        /// a different instance from the op before. Both must equal the op count, so a cached
        /// instance, or one instance shared across scopes, fails.
        /// </summary>
        static List<Candidate> ScopeCandidates(IDiAdapter[] adapters, Func<IDiAdapter, ScopedDep> op)
        {
            var candidates = new List<Candidate>();
            foreach (var a in adapters)
            {
                var local = a;
                long startConstructed = 0, fresh = 0;
                candidates.Add(new Candidate(a.Name,
                    () =>
                    {
                        long f = 0, prev = -1;
                        for (int i = 0; i < ScopeOps; i++) { var d = op(local); if (d.Serial != prev) f++; prev = d.Serial; }
                        fresh = f;
                    },
                    () => CompBench.Mix(ScopedDep.Constructed - startConstructed, fresh),
                    () => { startConstructed = ScopedDep.Constructed; fresh = 0; }));
            }
            return candidates;
        }

        static readonly long ScopeExpected = CompBench.Mix(ScopeOps, ScopeOps);

        void ParentScopedScenario(bool withHundred, string label)
        {
            // B1: the scoped type lives on the parent; every op is create child scope +
            // resolve + dispose. Adapters without a scoped lifetime (Zenject) are not candidates.
            var adapters = Adapters().Where(a => a.SupportsParentScoped).ToArray();
            try
            {
                foreach (var a in adapters)
                {
                    a.PrepareParentScoped(withHundred);
                    var first = a.ScopeParentRegistered();
                    var second = a.ScopeParentRegistered();
                    Assert.That(first.Value, Is.EqualTo(1), a.Name);
                    Assert.That(ReferenceEquals(first, second), Is.False, a.Name + ": each child scope must get its own scoped instance");
                    Assert.That(a.ScopeParentSameWithin(), Is.True, a.Name + ": one scope must resolve one instance (scoped, not transient)");
                    if (withHundred && !(a is ManualAdapter))
                        Assert.That(ExactHundred(a), Is.EqualTo(100), a.Name + ": the parent must hold the hundred transients");
                }
                var rows = CompBench.Run(Domain, label, ScopeOps, ScopeExpected, ScopeCandidates(adapters, a => a.ScopeParentRegistered()));
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => CompBench.Sink = a.ScopeParentRegistered()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void ScopeParentRegistered_1k() =>
            ParentScopedScenario(false, "Child scope, scoped type registered on the parent: create + resolve + dispose");

        [Test]
        public void ScopeParentRegistered_HundredInParent_1k() =>
            ParentScopedScenario(true, "Child scope, scoped type registered on a parent that also holds 100 transients: create + resolve + dispose");

        [Test]
        public void ScopeOwnRegistration_1k()
        {
            // B2: every op creates a scope that registers the type itself (Strada: CreateScope(Action<IScopeBuilder>)).
            var adapters = Adapters().Where(a => a.SupportsScopeRegistration).ToArray();
            try
            {
                foreach (var a in adapters)
                {
                    a.PrepareEmptyParent();
                    var first = a.ScopeOwnRegistration();
                    var second = a.ScopeOwnRegistration();
                    Assert.That(first.Value, Is.EqualTo(1), a.Name);
                    Assert.That(ReferenceEquals(first, second), Is.False, a.Name + ": each scope must build its own instance");
                    Assert.That(a.ScopeOwnSameWithin(), Is.True, a.Name + ": one scope must resolve one instance");
                }
                var rows = CompBench.Run(Domain, "Child scope, type registered inside the scope: create + register + resolve + dispose", ScopeOps, ScopeExpected, ScopeCandidates(adapters, a => a.ScopeOwnRegistration()));
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => CompBench.Sink = a.ScopeOwnRegistration()));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }
    }
}
