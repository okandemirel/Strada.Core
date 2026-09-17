using NUnit.Framework;
using Strada.Core.Sync;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// RT-05 follow-up. A shared intermediate is released by the first branch to go and
    /// disposed by the LAST consumer to leave; an operator the caller built with <c>new</c>
    /// is never disposed by the chain.
    /// </summary>
    [TestFixture]
    public class ReactiveChainOwnershipTests
    {
        [Test]
        public void DeferredRelease_CompletesWhenTheLastSubscriptionGoes()
        {
            var src = new ReactiveProperty<int>(1);
            var shared = src.Select(x => x * 2);
            var branch = shared.Where(x => x > 0);
            var token = shared.Subscribe(_ => { });

            branch.Dispose();
            Assert.That(src.SubscriberCount, Is.EqualTo(1), "the intermediate is still in use by the plain subscription");

            token.Dispose();
            Assert.That(src.SubscriberCount, Is.EqualTo(0), "the last consumer leaving must complete the deferred release");
        }

        [Test]
        public void DeferredRelease_CompletesWhenTheLastUntypedSubscriptionGoes()
        {
            var src = new ReactiveProperty<int>(1);
            var shared = src.Select(x => x * 2);
            var branch = shared.Where(x => x > 0);
            var untyped = shared.SubscribeUntyped(() => { });

            branch.Dispose();
            untyped.Dispose();

            Assert.That(src.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void DeferredRelease_CompletesWhenTheLastOperatorBranchGoes()
        {
            var src = new ReactiveProperty<int>(1);
            var shared = src.Select(x => x * 2);
            var left = shared.Where(x => x > 0);
            var right = shared.DistinctUntilChanged();

            left.Dispose();
            Assert.That(src.SubscriberCount, Is.EqualTo(1));
            right.Dispose();
            Assert.That(src.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void WithoutARelease_ASubscriptionEndingLeavesTheOperatorAlive()
        {
            var src = new ReactiveProperty<int>(1);
            var mapped = src.Select(x => x * 2);
            var token = mapped.Subscribe(_ => { });

            token.Dispose();

            src.Value = 5;
            Assert.That(mapped.Value, Is.EqualTo(10), "no downstream let go of it; the caller still holds it");
            Assert.That(src.SubscriberCount, Is.EqualTo(1));
            mapped.Dispose();
            Assert.That(src.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void AnOperatorBuiltWithNew_IsNotDisposedByTheChain()
        {
            var src = new ReactiveProperty<int>(1);
            var manual = new MappedProperty<int, int>(src, x => x + 1);
            var downstream = manual.Where(x => true);

            downstream.Dispose();

            src.Value = 13;
            Assert.That(manual.Value, Is.EqualTo(14), "the caller owns it; a downstream release must not dispose it");
            Assert.That(src.SubscriberCount, Is.EqualTo(1));
            manual.Dispose();
            Assert.That(src.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void AnOperatorBuiltWithNew_OwningItsSource_StillReleasesThatSource()
        {
            var src = new ReactiveProperty<int>(1);
            var chainOwned = src.Select(x => x);
            var manual = new FilteredProperty<int>(chainOwned, x => true, ownsSource: true);

            manual.Dispose();

            Assert.That(src.SubscriberCount, Is.EqualTo(0), "ownsSource governs the upstream, as before");
        }
    }
}
