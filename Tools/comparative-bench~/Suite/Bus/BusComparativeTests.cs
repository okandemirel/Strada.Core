using System.Collections.Generic;
using NUnit.Framework;

namespace Strada.ComparativeBench.Bus
{
    [TestFixture]
    [Category("Comparative")]
    public class BusComparativeTests
    {
        const string Domain = "Messaging";
        const int PublishOps = 100_000;
        const int ChurnOps = 10_000;

        static IBusAdapter[] Adapters() => new IBusAdapter[] { new CSharpEventAdapter(), new StradaBusAdapter(), new MessagePipeAdapter(), new ZenjectSignalBusAdapter() };

        void PublishScenario(int subscribers, string label)
        {
            var adapters = Adapters();
            try
            {
                foreach (var a in adapters) { a.Subscribe(subscribers); a.Publish(new Payload { Value = 1 }); Assert.That(a.Total, Is.EqualTo(subscribers), a.Name); }
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    long before = 0;
                    // Counts deliveries (one per handler invocation), not the payload sum, so fewer publishes
                    // with a bigger payload cannot pass. `before` is taken in the untimed Reset, so a skipped
                    // sample reads 0, not the previous delta.
                    candidates.Add(new Candidate(a.Name,
                        () => { for (int i = 0; i < PublishOps; i++) local.Publish(new Payload { Value = 1 }); },
                        () => local.Deliveries - before,
                        () => before = local.Deliveries));
                }
                var rows = CompBench.Run(Domain, label, PublishOps, (long)PublishOps * subscribers, candidates);
                foreach (var a in adapters) CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => a.Publish(new Payload { Value = 1 })));
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }

        [Test]
        public void Publish_OneSubscriber_100k() => PublishScenario(1, "Publish struct event, 1 subscriber");

        [Test]
        public void Publish_TenSubscribers_100k() => PublishScenario(10, "Publish struct event, 10 subscribers");

        [Test]
        public void SubscribeUnsubscribe_10k()
        {
            var adapters = Adapters();
            try
            {
                var candidates = new List<Candidate>();
                foreach (var a in adapters)
                {
                    var local = a;
                    // Op i subscribes handler i and unsubscribes handler i-1 (Reset leaves handler 0 live and
                    // the counters at zero). Then, untimed: exactly ChurnOps completed subscriptions and
                    // removals, and a publish reaches exactly one handler, the one with id ChurnOps.
                    candidates.Add(new Candidate(a.Name,
                        () => { for (int i = 1; i <= ChurnOps; i++) local.ChurnOp(i); },
                        () =>
                        {
                            var st = local.Churn;
                            long callsBefore = st.Calls;
                            local.Publish(new Payload { Value = 1 });
                            return CompBench.Mix(st.Subscribed, st.Removed, st.Calls - callsBefore, st.LastId);
                        },
                        () => local.ChurnReset()));
                }
                var rows = CompBench.Run(Domain, "Subscribe + unsubscribe churn (one subscribe and one unsubscribe per op)", ChurnOps, CompBench.Mix(ChurnOps, ChurnOps, 1, ChurnOps), candidates);
                foreach (var a in adapters) { a.ChurnReset(); int id = 0; CompBench.RecordAllocation(rows, a.Name, CompBench.Allocates(() => a.ChurnOp(++id))); }
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }
    }
}
