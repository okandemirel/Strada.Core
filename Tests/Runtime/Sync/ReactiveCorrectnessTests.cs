using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Sync;
using Strada.Core.Tests.Tests.Runtime.Services;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// M03-06 / M10-16: disposing a BindTo binding or a ComputedProperty left the chain
    /// operator it owned subscribed to the root forever.
    /// M03-07: bindings wrote the target's initial value with SetWithoutNotify, so the
    /// target's subscribers and anything derived from it stayed stale.
    /// M03-08: an unobserved ComputedProperty compared its next change against a stale cache.
    /// M03-09: removal by handler matched only the same delegate instance, so a method group
    /// passed again (OffAdd(OnItemAdded)) never removed anything.
    /// </summary>
    [TestFixture]
    public class ReactiveCorrectnessTests
    {
        // --- M03-06 / M10-16 ----------------------------------------------------------------

        [Test]
        public void DisposingBindTo_ReleasesTheChainOperatorItOwns()
        {
            var hp = new ReactiveProperty<int>(1);
            var target = new ReactiveProperty<int>();

            var binding = hp.Select(x => x * 2).BindTo(target);
            Assert.That(hp.SubscriberCount, Is.EqualTo(1));

            binding.Dispose();
            Assert.That(hp.SubscriberCount, Is.EqualTo(0), "the Select stayed subscribed to its root");
        }

        [Test]
        public void DisposingConvertedBindTo_ReleasesTheChainOperatorItOwns()
        {
            var hp = new ReactiveProperty<int>(1);
            var label = new ReactiveProperty<string>();

            var binding = hp.Where(x => x > 0).BindTo(label, x => x.ToString());
            binding.Dispose();

            Assert.That(hp.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void DisposingBindTo_OverAThrottle_ReleasesIt()
        {
            var hp = new ReactiveProperty<int>(1);
            var target = new ReactiveProperty<int>();
            int before = PlayerLoopProbe.UpdateCallbackCount();

            var binding = hp.Throttle(1f).BindTo(target);
            Assert.That(PlayerLoopProbe.UpdateCallbackCount(), Is.EqualTo(before + 1));
            binding.Dispose();

            Assert.That(hp.SubscriberCount, Is.EqualTo(0), "the Throttle stayed subscribed");
            Assert.That(PlayerLoopProbe.UpdateCallbackCount(), Is.EqualTo(before), "the Throttle's PlayerLoop callback stayed registered");
        }

        [Test]
        public void DisposingBindTo_KeepsASharedOperatorAliveForItsOtherConsumer()
        {
            var hp = new ReactiveProperty<int>(1);
            var a = new ReactiveProperty<int>();
            var b = new ReactiveProperty<int>();
            var shared = hp.Select(x => x + 1);

            var first = shared.BindTo(a);
            var second = shared.BindTo(b);
            first.Dispose();

            hp.Value = 5;
            Assert.That(b.Value, Is.EqualTo(6), "the other binding still uses the shared Select");

            second.Dispose();
            Assert.That(hp.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void DisposingBindTo_LeavesACallerOwnedSourceAlone()
        {
            var hp = new ReactiveProperty<int>(1);
            var mine = new MappedProperty<int, int>(hp, x => x * 3);
            var target = new ReactiveProperty<int>();

            mine.BindTo(target).Dispose();

            hp.Value = 2;
            Assert.That(mine.Value, Is.EqualTo(6), "a source built with new belongs to the caller");
            mine.Dispose();
        }

        [Test]
        public void DisposingComputedProperty_ReleasesTheChainOperatorsItOwns()
        {
            var hp = new ReactiveProperty<int>(1);

            var computed = ComputedProperty<bool>.From(hp.Select(x => x * 2), x => x > 10);
            computed.Dispose();

            Assert.That(hp.SubscriberCount, Is.EqualTo(0));
        }

        // --- M03-07 -------------------------------------------------------------------------

        [Test]
        public void BindTo_InitialValue_NotifiesTheTargetsSubscribers()
        {
            var target = new ReactiveProperty<int>(0);
            int seen = -1;
            target.Subscribe(v => seen = v);
            var doubled = target.Select(x => x * 2);

            var binding = new ReactiveProperty<int>(3).BindTo(target);

            Assert.That(seen, Is.EqualTo(3));
            Assert.That(doubled.Value, Is.EqualTo(6));
            binding.Dispose();
            doubled.Dispose();
        }

        [Test]
        public void ConvertedBindTo_InitialValue_NotifiesTheTargetsSubscribers()
        {
            var target = new ReactiveProperty<string>("");
            string seen = null;
            target.Subscribe(v => seen = v);

            var binding = new ReactiveProperty<int>(7).BindTo(target, x => x.ToString());

            Assert.That(seen, Is.EqualTo("7"));
            binding.Dispose();
        }

        [Test]
        public void TwoWayBindings_InitialValue_NotifiesTheTargetsSubscribersOnce()
        {
            var source = new ReactiveProperty<int>(4);
            var target = new ReactiveProperty<int>(0);
            var calls = new List<int>();
            target.Subscribe(calls.Add);

            var binding = new TwoWayBinding<int>(source, target);

            Assert.That(calls, Is.EqualTo(new[] { 4 }));
            Assert.That(source.Value, Is.EqualTo(4), "the initial sync must not echo back");
            binding.Dispose();

            var text = new ReactiveProperty<string>("");
            var seenText = new List<string>();
            text.Subscribe(seenText.Add);
            int inverseCalls = 0;
            var converted = new TwoWayBinding<int, string>(source, text, i => i.ToString(), t => { inverseCalls++; return int.Parse(t); });
            Assert.That(seenText, Is.EqualTo(new[] { "4" }), "one notification");
            Assert.That(inverseCalls, Is.EqualTo(0), "the initial sync must not run the inverse converter");
            converted.Dispose();
        }

        [Test]
        public void ValidatedBinding_InitialValue_NotifiesTheTargetsSubscribers()
        {
            var target = new ReactiveProperty<int>(0);
            int seen = -1;
            target.Subscribe(v => seen = v);

            var binding = new ValidatedBinding<int>(new ReactiveProperty<int>(9), target, v => v >= 0);

            Assert.That(seen, Is.EqualTo(9));
            binding.Dispose();
        }

        // --- M03-08 -------------------------------------------------------------------------

        [Test]
        public void ComputedProperty_SubscribedAfterAnUnobservedChange_NotifiesTheNextRealChange()
        {
            var hp = new ReactiveProperty<int>(100);
            var isFull = ComputedProperty<bool>.From(hp, h => h == 100);

            hp.Value = 50;          // nobody listening, Value not read: the cache is stale (true)
            var seen = new List<bool>();
            isFull.Subscribe(seen.Add);
            hp.Value = 100;         // false -> true

            Assert.That(seen, Is.EqualTo(new[] { true }), "the false -> true change was compared against a stale true");
            isFull.Dispose();
        }

        [Test]
        public void ComputedProperty_SubscribedAfterAnUnobservedChange_DoesNotReportASpuriousChange()
        {
            var hp = new ReactiveProperty<int>(100);
            var isFull = ComputedProperty<bool>.From(hp, h => h == 100);

            hp.Value = 50;          // cache stays true while the real value is false
            var seen = new List<bool>();
            isFull.Subscribe(seen.Add);
            hp.Value = 40;          // false -> false: no change

            Assert.That(seen, Is.Empty);
            isFull.Dispose();
        }

        // --- M03-09 -------------------------------------------------------------------------

        private sealed class Listener
        {
            public int Added, Removed, Cleared, Changed;
            public void OnAdded(int item) => Added++;
            public void OnRemoved(int item) => Removed++;
            public void OnCleared() => Cleared++;
            public void OnChanged(int value) => Changed++;
        }

        [Test]
        public void ReactiveCollection_OffWithAMethodGroup_RemovesTheHandler()
        {
            var items = new ReactiveCollection<int>();
            var listener = new Listener();
            items.OnAdd(listener.OnAdded);
            items.OnRemove(listener.OnRemoved);
            items.OnClear(listener.OnCleared);

            items.OffAdd(listener.OnAdded);
            items.OffRemove(listener.OnRemoved);
            items.OffClear(listener.OnCleared);

            items.Add(1);
            items.Remove(1);
            items.Clear();

            Assert.That(listener.Added + listener.Removed + listener.Cleared, Is.EqualTo(0));
        }

        [Test]
        public void ReactiveProperty_UnsubscribeWithAMethodGroup_RemovesTheHandler()
        {
            var prop = new ReactiveProperty<int>();
            var listener = new Listener();
            prop.Subscribe(listener.OnChanged);

            prop.Unsubscribe(listener.OnChanged);
            prop.Value = 1;

            Assert.That(listener.Changed, Is.EqualTo(0));
            Assert.That(prop.SubscriberCount, Is.EqualTo(0));
        }

        private sealed class OrderLog
        {
            public readonly List<string> Calls = new();
            public void A(int _) => Calls.Add("A");
        }

        [Test]
        public void ReactiveProperty_TokenRemovesItsOwnInstance_NotAnEqualOneAddedSeparately()
        {
            var prop = new ReactiveProperty<int>();
            var log = new OrderLog();
            var token = prop.Subscribe(log.A);              // A #1
            prop.Subscribe(_ => log.Calls.Add("X"));        // a distinguishable handler between
            prop.Subscribe(log.A);                          // A #2, an equal delegate

            token.Dispose();
            prop.Value = 1;

            Assert.That(log.Calls, Is.EqualTo(new[] { "X", "A" }), "the token removed the equal later registration, not its own");
        }

        [Test]
        public void ReactiveProperty_StaleTokenAfterClear_DoesNotRemoveAnEqualResubscription()
        {
            var prop = new ReactiveProperty<int>();
            var listener = new Listener();
            var stale = prop.Subscribe(listener.OnChanged);
            prop.Clear();
            prop.Subscribe(listener.OnChanged);             // a fresh, equal delegate

            stale.Dispose();
            prop.Value = 1;

            Assert.That(listener.Changed, Is.EqualTo(1));
        }

        // --- review round 1: scope ownership, setup convergence, failed construction ---------

        [Test]
        public void ScopeCreatedOperator_SurvivesADisposedDownstreamBinding()
        {
            using var scope = new BindingScope();
            var source = new ReactiveProperty<int>(1);
            var doubled = scope.Select(source, x => x * 2);

            doubled.BindTo(new ReactiveProperty<int>()).Dispose();
            source.Value = 5;

            Assert.That(doubled.Value, Is.EqualTo(10), "the scope owns the operator while it is alive");
        }

        [Test]
        public void BindTo_WhenATargetSubscriberNormalizesTheSource_Converges()
        {
            var source = new ReactiveProperty<int>(101);
            var target = new ReactiveProperty<int>(0);
            target.Subscribe(v => { if (v > 100) source.Value = 100; });
            int lastSeen = -1;
            target.Subscribe(v => lastSeen = v);             // subscribed after the normalizer

            var binding = source.BindTo(target);

            Assert.That(source.Value, Is.EqualTo(100));
            Assert.That(target.Value, Is.EqualTo(100));
            Assert.That(lastSeen, Is.EqualTo(100), "a later target subscriber was left on the stale value");
            binding.Dispose();
        }

        [Test]
        public void TwoWayBinding_WhenATargetSubscriberNormalizesTheSource_Converges()
        {
            var source = new ReactiveProperty<int>(101);
            var target = new ReactiveProperty<int>(0);
            target.Subscribe(v => { if (v > 100) source.Value = 100; });
            int lastSeen = -1;
            target.Subscribe(v => lastSeen = v);             // subscribed after the normalizer

            var binding = new TwoWayBinding<int>(source, target);

            Assert.That(source.Value, Is.EqualTo(100));
            Assert.That(target.Value, Is.EqualTo(100));
            Assert.That(lastSeen, Is.EqualTo(100), "a later target subscriber was left on the stale value");
            binding.Dispose();
        }

        // --- review round 2: bounded setup, ownership through Track/Add --------------------

        // A target subscriber that flips the source on every write never settles. The cap keeps
        // the broken behaviour finite so the test fails instead of hanging.
        private static Action<bool> Flipper(ReactiveProperty<bool> source, Func<int> calls, Action count)
            => v => { if (calls() >= 1000) return; count(); source.Value = !v; };

        [Test]
        public void BindTo_WhenSetupNeverSettles_ThrowsAndReleasesItsSubscription()
        {
            var source = new ReactiveProperty<bool>(true);
            var target = new ReactiveProperty<bool>(false);
            int calls = 0;
            target.Subscribe(Flipper(source, () => calls, () => calls++));

            Assert.Throws<InvalidOperationException>(() => source.BindTo(target));

            Assert.That(calls, Is.LessThan(1000));
            Assert.That(source.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void ConvertedBindTo_WhenSetupNeverSettles_ThrowsAndReleasesItsSubscription()
        {
            var source = new ReactiveProperty<bool>(true);
            var target = new ReactiveProperty<bool>(false);
            int calls = 0;
            target.Subscribe(Flipper(source, () => calls, () => calls++));

            Assert.Throws<InvalidOperationException>(() => source.BindTo(target, b => b));

            Assert.That(calls, Is.LessThan(1000));
            Assert.That(source.SubscriberCount, Is.EqualTo(0));
        }

        [Test]
        public void TwoWayBindings_WhenSetupNeverSettles_ThrowAndReleaseTheirSubscriptions()
        {
            var source = new ReactiveProperty<bool>(true);
            var target = new ReactiveProperty<bool>(false);
            int calls = 0;
            target.Subscribe(Flipper(source, () => calls, () => calls++));

            Assert.Throws<InvalidOperationException>(() => new TwoWayBinding<bool>(source, target));
            Assert.Throws<InvalidOperationException>(() => new TwoWayBinding<bool, bool>(source, target, b => b, b => b));
            Assert.Throws<InvalidOperationException>(() => new ValidatedBinding<bool>(source, target, _ => true));

            Assert.That(calls, Is.LessThan(3000));
            Assert.That(source.SubscriberCount, Is.EqualTo(0));
            Assert.That(target.SubscriberCount, Is.EqualTo(1), "only the test's own subscriber remains");
        }

        [Test]
        public void OperatorTrackedByAScope_SurvivesADisposedDownstreamBinding()
        {
            using var scope = new BindingScope();
            var source = new ReactiveProperty<int>(1);
            var doubled = scope.Track(source.Select(x => x * 2));

            doubled.BindTo(new ReactiveProperty<int>()).Dispose();
            source.Value = 6;

            Assert.That(doubled.Value, Is.EqualTo(12));
        }

        [Test]
        public void OperatorAddedToAScope_SurvivesADisposedDownstreamBinding()
        {
            using var scope = new BindingScope();
            var source = new ReactiveProperty<int>(1);
            var doubled = source.Select(x => x * 2);
            scope.Add(doubled);

            doubled.BindTo(new ReactiveProperty<int>()).Dispose();
            source.Value = 6;

            Assert.That(doubled.Value, Is.EqualTo(12));
        }

        [Test]
        public void OperatorTrackedByAScope_SurvivesADisposedComputedConsumer()
        {
            using var scope = new BindingScope();
            var source = new ReactiveProperty<int>(1);
            var doubled = scope.Track(source.Select(x => x * 2));

            ComputedProperty<int>.From(doubled, x => x + 1).Dispose();
            source.Value = 6;

            Assert.That(doubled.Value, Is.EqualTo(12));
        }

        [Test]
        public void BindTo_WhenATargetSubscriberThrows_ReleasesWhatItSubscribed()
        {
            var hp = new ReactiveProperty<int>(1);
            var target = new ReactiveProperty<int>(0);
            target.Subscribe(_ => throw new InvalidOperationException("target subscriber failed"));

            Assert.Throws<InvalidOperationException>(() => hp.Select(x => x * 2).BindTo(target));

            Assert.That(hp.SubscriberCount, Is.EqualTo(0), "the chain operator stayed subscribed to its root");
        }

        [Test]
        public void TwoWayBinding_WhenATargetSubscriberThrows_ReleasesWhatItSubscribed()
        {
            var source = new ReactiveProperty<int>(1);
            var target = new ReactiveProperty<int>(0);
            target.Subscribe(_ => throw new InvalidOperationException("target subscriber failed"));

            Assert.Throws<InvalidOperationException>(() => new TwoWayBinding<int>(source, target));

            Assert.That(source.SubscriberCount, Is.EqualTo(0));
            Assert.That(target.SubscriberCount, Is.EqualTo(1), "only the test's own subscriber remains");
        }
    }
}
