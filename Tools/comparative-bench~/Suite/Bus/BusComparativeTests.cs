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
                    candidates.Add(new Candidate(a.Name,
                        () => { before = local.Total; for (int i = 0; i < PublishOps; i++) local.Publish(new Payload { Value = 1 }); },
                        () => local.Total - before));
                }
                var rows = CompBench.Run(Domain, label, PublishOps, candidates);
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
                    candidates.Add(new Candidate(a.Name, () => { for (int i = 0; i < ChurnOps; i++) local.SubscribeUnsubscribe(); }));
                }
                CompBench.Run(Domain, "Subscribe + unsubscribe churn", ChurnOps, candidates);
            }
            finally { foreach (var a in adapters) a.Dispose(); }
        }
    }
}
