using System;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using Strada.Core.Communication;

namespace Strada.Core.Tests.Tests.Runtime.Communication
{
    /// <summary>
    /// An event channel's writers swap the handler array with a compare-and-swap instead of a
    /// lock, and copy short arrays with loops instead of Array.Copy. These pin what that must
    /// not change: no concurrent subscribe or unsubscribe is lost, and removal keeps the order
    /// of the survivors on both sides of the loop/Array.Copy boundary (16 handlers).
    /// </summary>
    [TestFixture]
    public class EventBusChannelSwapTests
    {
        private struct Ping { }

        [Test]
        public void ConcurrentSubscribeAndDispose_LosesNoUpdate()
        {
            const int threads = 8;
            const int opsPerThread = 2000;
            using var bus = new EventBus();
            // A handler that stays for the whole run, so the array never collapses to empty
            // and every writer copies a non-trivial snapshot.
            int anchorCalls = 0;
            using var anchor = bus.Subscribe<Ping>(_ => anchorCalls++);

            var calls = new int[threads * opsPerThread];
            var kept = new bool[threads * opsPerThread];
            var start = new Barrier(threads);
            var workers = new Thread[threads];
            var failures = new List<Exception>();
            for (int t = 0; t < threads; t++)
            {
                int thread = t;
                workers[t] = new Thread(() =>
                {
                    try
                    {
                        start.SignalAndWait();
                        SubscriptionToken previous = null;
                        for (int i = 0; i < opsPerThread; i++)
                        {
                            int slot = thread * opsPerThread + i;
                            var token = bus.Subscribe<Ping>(_ => Interlocked.Increment(ref calls[slot]));
                            // Every third subscription is kept; the others are removed one op
                            // later, so subscribes and unsubscribes from all threads interleave.
                            if (previous != null) previous.Dispose();
                            if (i % 3 == 0) { kept[slot] = true; previous = null; }
                            else previous = token;
                        }
                        previous?.Dispose();
                    }
                    catch (Exception e) { lock (failures) failures.Add(e); }
                });
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            Assert.That(failures, Is.Empty);

            int expectedLive = 0;
            foreach (var k in kept) if (k) expectedLive++;
            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(expectedLive + 1), "a concurrent subscribe or unsubscribe was lost");

            bus.Publish(new Ping());
            Assert.That(anchorCalls, Is.EqualTo(1));
            for (int i = 0; i < calls.Length; i++)
                Assert.That(calls[i], Is.EqualTo(kept[i] ? 1 : 0), $"handler {i} (kept: {kept[i]})");
        }

        [Test]
        public void ConcurrentSubscribe_DuringAnInFlightPublish_JoinsOnlyTheNextPublish()
        {
            const int originals = 8;
            const int threads = 6;
            const int perThread = 100;
            using var bus = new EventBus();

            // Handler 0 blocks the first publish that reaches it, so that publish is provably in
            // flight while other threads subscribe. Every subscription has its own counter, so a
            // handler that runs twice cannot stand in for one that never ran.
            var originalCalls = new int[originals];
            using var entered = new ManualResetEventSlim(false);
            using var release = new ManualResetEventSlim(false);
            int gateUsed = 0;
            var tokens = new List<SubscriptionToken>();
            tokens.Add(bus.Subscribe<Ping>(_ =>
            {
                Interlocked.Increment(ref originalCalls[0]);
                if (Interlocked.Exchange(ref gateUsed, 1) == 0)
                {
                    entered.Set();
                    release.Wait(TimeSpan.FromSeconds(30));
                }
            }));
            for (int i = 1; i < originals; i++) { int k = i; tokens.Add(bus.Subscribe<Ping>(_ => Interlocked.Increment(ref originalCalls[k]))); }

            Exception publishFailure = null;
            var publisher = new Thread(() => { try { bus.Publish(new Ping()); } catch (Exception e) { publishFailure = e; } });
            publisher.Start();
            Assert.That(entered.Wait(TimeSpan.FromSeconds(30)), Is.True, "the in-flight publish never reached the first handler");

            var addedCalls = new int[threads * perThread];
            var start = new Barrier(threads);
            var workers = new Thread[threads];
            var failures = new List<Exception>();
            for (int t = 0; t < threads; t++)
            {
                int thread = t;
                workers[t] = new Thread(() =>
                {
                    try
                    {
                        start.SignalAndWait();
                        for (int i = 0; i < perThread; i++)
                        {
                            int slot = thread * perThread + i;
                            var token = bus.Subscribe<Ping>(_ => Interlocked.Increment(ref addedCalls[slot]));
                            lock (tokens) tokens.Add(token);
                        }
                    }
                    catch (Exception e) { lock (failures) failures.Add(e); }
                });
                workers[t].Start();
            }
            foreach (var w in workers) w.Join();
            Assert.That(failures, Is.Empty);
            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(originals + threads * perThread));

            release.Set();
            Assert.That(publisher.Join(TimeSpan.FromSeconds(30)), Is.True, "the in-flight publish did not finish");
            Assert.That(publishFailure, Is.Null);

            // The in-flight publish walked the snapshot it started with: each original exactly
            // once, none of the handlers added while it was blocked.
            for (int i = 0; i < originals; i++) Assert.That(originalCalls[i], Is.EqualTo(1), $"original handler {i}, in-flight publish");
            for (int i = 0; i < addedCalls.Length; i++) Assert.That(addedCalls[i], Is.EqualTo(0), $"added handler {i}, in-flight publish");

            // The next publish reaches every handler exactly once.
            bus.Publish(new Ping());
            for (int i = 0; i < originals; i++) Assert.That(originalCalls[i], Is.EqualTo(2), $"original handler {i}, next publish");
            for (int i = 0; i < addedCalls.Length; i++) Assert.That(addedCalls[i], Is.EqualTo(1), $"added handler {i}, next publish");

            foreach (var token in tokens) token.Dispose();
        }

        // Sizes on both sides of the 16-handler loop/Array.Copy boundary, and the small ones.
        private static readonly int[] Sizes = { 1, 2, 3, 15, 16, 17, 18, 40 };

        [Test]
        public void Subscribe_KeepsOrder_AcrossTheCopyBoundary([ValueSource(nameof(Sizes))] int size)
        {
            using var bus = new EventBus();
            var order = new List<int>();
            for (int i = 0; i < size; i++) { int k = i; bus.Subscribe<Ping>(_ => order.Add(k)); }

            bus.Publish(new Ping());

            var expected = new List<int>();
            for (int i = 0; i < size; i++) expected.Add(i);
            Assert.That(order, Is.EqualTo(expected));
        }

        [Test]
        public void Dispose_RemovesOnlyItsHandler_AndKeepsOrder_AcrossTheCopyBoundary([ValueSource(nameof(Sizes))] int size)
        {
            foreach (int removed in new[] { 0, size / 2, size - 1 })
            {
                using var bus = new EventBus();
                var order = new List<int>();
                var tokens = new SubscriptionToken[size];
                for (int i = 0; i < size; i++) { int k = i; tokens[i] = bus.Subscribe<Ping>(_ => order.Add(k)); }

                tokens[removed].Dispose();
                bus.Publish(new Ping());

                var expected = new List<int>();
                for (int i = 0; i < size; i++) if (i != removed) expected.Add(i);
                Assert.That(order, Is.EqualTo(expected), $"size {size}, removed {removed}");
                Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(size - 1));
            }
        }

        private sealed class Heavy
        {
            public readonly byte[] Payload = new byte[64 * 1024];
            public void Handle(Ping _) => Payload[0]++;
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private static SubscriptionToken SubscribeHeavies(EventBus bus, List<WeakReference> refs, int count)
        {
            SubscriptionToken first = null;
            for (int i = 0; i < count; i++)
            {
                var heavy = new Heavy();
                refs.Add(new WeakReference(heavy));
                var token = bus.Subscribe<Ping>(heavy.Handle);
                if (first == null) first = token;
            }
            return first;
        }

        [Test]
        public void Clear_EmptiesTheRetiredChannel_SoAStaleTokenPinsNoOtherHandler()
        {
            // A token from before Clear keeps its channel reachable (it unsubscribes from that
            // channel, see EventBus.Subscribe); Clear must empty that channel, or the one token
            // keeps every other handler, and what it captured, alive. A conservative stack scan
            // may keep a stray one.
            using var bus = new EventBus();
            var refs = new List<WeakReference>();
            var stale = SubscribeHeavies(bus, refs, 64);

            bus.Clear();
            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }

            int alive = 0;
            foreach (var r in refs) if (r.IsAlive) alive++;
            Assert.That(alive, Is.LessThanOrEqualTo(4), "handlers of a cleared bus kept alive by a stale token");
            GC.KeepAlive(stale);
            stale.Dispose();
        }

        [Test]
        public void SubscribeUnsubscribeChurn_LeavesExactlyTheLastHandler()
        {
            using var bus = new EventBus();
            int lastId = -1, calls = 0;
            SubscriptionToken live = null;
            for (int id = 0; id <= 1000; id++)
            {
                int me = id;
                var token = bus.Subscribe<Ping>(_ => { calls++; lastId = me; });
                live?.Dispose();
                live = token;
            }

            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(1));
            bus.Publish(new Ping());
            Assert.That(calls, Is.EqualTo(1));
            Assert.That(lastId, Is.EqualTo(1000));
            live.Dispose();
            live.Dispose();
            Assert.That(bus.GetSubscriberCount<Ping>(), Is.EqualTo(0));
        }
    }
}
