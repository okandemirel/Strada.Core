using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Sync;
using Unity.Collections.LowLevel.Unsafe;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// Behaviour the allocation-free binding compare and the reused AllViews snapshot must
    /// keep (Faz 2, M03-11 / M03-12). The allocation side is gated in AllocationRegressionTests.
    /// </summary>
    [TestFixture]
    public class SyncHotPathTests
    {
        private EntityManager _em;

        [SetUp]
        public void SetUp() => _em = new EntityManager();

        [TearDown]
        public void TearDown() => _em?.Dispose();

        // One byte then an int: three padding bytes the compiler never writes.
        private struct Padded : IComponent { public byte A; public int B; }
        private struct Health : IComponent { public float Current; public int Ticks; }

        [Test]
        public unsafe void AutoSyncBinding_PaddingOnlyDifference_FiresAtMostOnce_AndRealChangesAreNeverMissed()
        {
            var e = _em.CreateEntity();
            _em.AddComponent(e, new Padded { A = 1, B = 2 });
            int changes = 0;
            var binding = new AutoSyncBinding<Padded>(_em, e, _ => changes++);

            binding.Sync();
            Assert.AreEqual(0, changes, "nothing changed yet");

            // Garbage in the padding only: field-wise the value is equal. A bitwise compare may
            // call that a change — an extra, harmless sync — but it must not keep firing.
            ref var stored = ref _em.GetComponentRef<Padded>(e);
            byte* raw = (byte*)UnsafeUtility.AddressOf(ref stored);
            Assert.AreEqual(8, UnsafeUtility.SizeOf<Padded>(), "the test needs the padded layout");
            raw[1] = 0xAB; raw[2] = 0xCD; raw[3] = 0xEF;

            binding.Sync();
            int afterPadding = changes;
            Assert.LessOrEqual(afterPadding, 1, "a padding-only difference is at most one extra change");
            binding.Sync();
            binding.Sync();
            Assert.AreEqual(afterPadding, changes, "a padding-only difference must not report a change on every Sync");
            Assert.IsFalse(binding.IsDirty);

            // Real changes, to either field, are always seen.
            _em.GetComponentRef<Padded>(e).B = 3;
            binding.Sync();
            Assert.AreEqual(afterPadding + 1, changes, "a change to B was missed");
            Assert.AreEqual(3, binding.Value.B);

            _em.GetComponentRef<Padded>(e).A = 9;
            binding.Sync();
            Assert.AreEqual(afterPadding + 2, changes, "a change to A was missed");
            Assert.AreEqual(9, binding.Value.A);
        }

        [Test]
        public void AutoSyncBinding_FloatSignedZeroAndNaN_DoNotMissChangesOrLatch()
        {
            var e = _em.CreateEntity();
            _em.AddComponent(e, new Health { Current = 0f });
            int changes = 0;
            var binding = new AutoSyncBinding<Health>(_em, e, _ => changes++);

            // -0 == +0 by value but not by bits: at most one extra change, then quiet.
            _em.SetComponent(e, new Health { Current = -0f });
            binding.Sync();
            int afterZero = changes;
            Assert.LessOrEqual(afterZero, 1);
            binding.Sync();
            Assert.AreEqual(afterZero, changes);

            // NaN to NaN (same bits) is not a change; NaN to a number is.
            _em.SetComponent(e, new Health { Current = float.NaN });
            binding.Sync();
            int afterNaN = changes;
            Assert.AreEqual(afterZero + 1, afterNaN, "a change to NaN was missed");
            binding.Sync();
            Assert.AreEqual(afterNaN, changes, "NaN must not report a change on every Sync");
            _em.SetComponent(e, new Health { Current = 1f });
            binding.Sync();
            Assert.AreEqual(afterNaN + 1, changes);
        }

        [Test]
        public void ComponentBinding_ValueTypeProperty_ReportsEachChangeOnce()
        {
            var e = _em.CreateEntity();
            _em.AddComponent(e, new Health { Current = 5f, Ticks = 1 });
            var seen = new List<float>();
            var binding = new ComponentBinding<Health, float>(_em, e, c => c.Current, v => seen.Add(v));

            binding.Sync();
            Assert.IsEmpty(seen, "initial value is not a change");
            _em.SetComponent(e, new Health { Current = 5f, Ticks = 2 });
            binding.Sync();
            Assert.IsEmpty(seen, "a change to another field is not a change of this property");
            _em.SetComponent(e, new Health { Current = 7f, Ticks = 2 });
            binding.Sync();
            binding.Sync();
            CollectionAssert.AreEqual(new[] { 7f }, seen);
            Assert.AreEqual(7f, binding.Value);
        }

        // Typed equality by identity only; Equals(object) is ValueType's field-wise compare.
        private struct ScoreEntry : IEquatable<ScoreEntry>
        {
            public int PlayerId;
            public int Score;
            public bool Equals(ScoreEntry other) => PlayerId == other.PlayerId;
        }
        private struct Scoreboard : IComponent { public ScoreEntry Entry; }

        [Test]
        public void ComponentBinding_PropertyWithNarrowerTypedEquality_StillReportsEveryChange()
        {
            // Codex Faz 2 round 2, B3: the default comparison must not switch to an
            // IEquatable<T> that disagrees with Equals(object): a Score change was missed and
            // the binding kept the stale value while reporting Synced.
            var e = _em.CreateEntity();
            _em.AddComponent(e, new Scoreboard { Entry = new ScoreEntry { PlayerId = 1, Score = 10 } });
            int changes = 0;
            var binding = new ComponentBinding<Scoreboard, ScoreEntry>(_em, e, c => c.Entry, _ => changes++);

            _em.SetComponent(e, new Scoreboard { Entry = new ScoreEntry { PlayerId = 1, Score = 20 } });
            binding.Sync();

            Assert.AreEqual(1, changes, "a change to Score must notify");
            Assert.AreEqual(20, binding.Value.Score);
            Assert.AreEqual(BindingSyncState.Synced, binding.SyncState);
        }

        [Test]
        public void ComponentBinding_ReferenceTypeProperty_UsesValueEquality()
        {
            // EqualityComparer<string>.Default is string.Equals: an equal string built anew is
            // not a change, exactly as object.Equals(a, b) behaved.
            var e = _em.CreateEntity();
            _em.AddComponent(e, new Health { Ticks = 1 });
            int changes = 0;
            var binding = new ComponentBinding<Health, string>(_em, e, c => "t" + c.Ticks, _ => changes++);

            binding.Sync();
            Assert.AreEqual(0, changes);
            _em.SetComponent(e, new Health { Ticks = 2 });
            binding.Sync();
            Assert.AreEqual(1, changes);
        }

        // ---------------------------------------------------------------- AllViews snapshot

        /// <summary>A view whose one binding runs a test callback on every Sync.</summary>
        private sealed class HookView : EntityView
        {
            public Action<HookView> OnSync;
            public int Syncs;
            protected override void OnBind() => AddBinding(new HookBinding(this));

            private sealed class HookBinding : IComponentBinding
            {
                private readonly HookView _view;
                public HookBinding(HookView view) => _view = view;
                public void Sync() { _view.Syncs++; _view.OnSync?.Invoke(_view); }
                public void Push() { }
                public bool IsDirty => true;
                public Type ComponentType => typeof(Health);
                public BindingSyncState SyncState => BindingSyncState.Synced;
                public string LastError => null;
                public void Dispose() { }
            }
        }

        private readonly List<GameObject> _objects = new List<GameObject>();

        [TearDown]
        public void DestroyObjects()
        {
            foreach (var go in _objects) if (go != null) UnityEngine.Object.DestroyImmediate(go);
            _objects.Clear();
        }

        private HookView NewView(ViewRegistry registry, out Entity entity)
        {
            var go = new GameObject("HookView");
            _objects.Add(go);
            var view = go.AddComponent<HookView>();
            entity = _em.CreateEntity();
            registry.Register(view, entity);
            return view;
        }

        [Test]
        public void ViewRegistry_UnregisterSelfDuringSync_VisitsEveryOtherViewOnce()
        {
            var registry = new ViewRegistry(_em, null);
            var views = new HookView[4];
            for (int i = 0; i < views.Length; i++) views[i] = NewView(registry, out _);
            views[1].OnSync = v => registry.Unregister(v);

            registry.SyncAll();

            foreach (var v in views) Assert.AreEqual(1, v.Syncs, "every view of the pass is synced exactly once");
            Assert.AreEqual(3, registry.ViewCount);
            Assert.AreEqual(3, registry.AllViews.Count, "the next snapshot reflects the removal");
            registry.Dispose();
        }

        [Test]
        public void ViewRegistry_UnregisterLaterViewAndSpawnDuringSync_DoNotDisturbThePass()
        {
            var registry = new ViewRegistry(_em, null);
            var views = new HookView[4];
            for (int i = 0; i < views.Length; i++) views[i] = NewView(registry, out _);
            HookView spawned = null;
            views[0].OnSync = v =>
            {
                views[0].OnSync = null;
                foreach (var other in views) if (other != views[0]) registry.Unregister(other);
                spawned = NewView(registry, out _);
            };

            var before = registry.AllViews;
            Assert.DoesNotThrow(() => registry.ForceSyncAll());

            // The pass walked the snapshot it started with: the unregistered views were still
            // in it, and the view spawned mid-pass waits for the next pass.
            foreach (var v in views) Assert.AreEqual(1, v.Syncs);
            Assert.AreEqual(0, spawned.Syncs);
            Assert.AreEqual(4, before.Count, "the list the pass started from is not changed during it");

            registry.ForceSyncAll();
            Assert.AreEqual(1, spawned.Syncs);
            Assert.AreEqual(2, views[0].Syncs);
            Assert.AreEqual(1, views[2].Syncs, "an unregistered view is no longer synced");
            registry.Dispose();
        }

        [Test]
        public void ViewRegistry_AllViewsHandedOut_IsNotChangedByLaterMembershipChangesOrReads()
        {
            // Codex Faz 2 review #2: a caller iterating a snapshot it was given, and reading
            // AllViews again inside the loop, must still visit every view it was given.
            var registry = new ViewRegistry(_em, null);
            for (int i = 0; i < 3; i++) NewView(registry, out _);
            var views = registry.AllViews;
            int count = views.Count;
            int visited = 0;
            foreach (var view in views)
            {
                registry.Unregister(view);
                _ = registry.AllViews.Count;
                visited++;
            }
            Assert.AreEqual(3, visited);
            Assert.AreEqual(count, views.Count, "a snapshot already handed out does not change");
            Assert.AreEqual(0, registry.AllViews.Count);
            registry.Dispose();
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        private void PopulateEveryCacheThenClear(ViewRegistry registry, List<WeakReference> refs, int count)
        {
            var views = new HookView[count];
            for (int i = 0; i < count; i++)
            {
                var go = new GameObject("Retained" + i);
                views[i] = go.AddComponent<HookView>();
                registry.Register(views[i], _em.CreateEntity());
                refs.Add(new WeakReference(views[i]));
            }
            _ = registry.AllViews.Count;                 // the public snapshot
            bool nested = false;
            views[0].OnSync = v =>
            {
                if (nested) return;
                nested = true;
                registry.SyncAll();                      // the depth-1 pass buffer
                nested = false;
            };
            registry.SyncAll();                          // the depth-0 pass buffer
            registry.Clear();
            foreach (var v in views) UnityEngine.Object.DestroyImmediate(v.gameObject);
        }

        [Test]
        public void ViewRegistry_RemovedViews_AreNotRetainedByItsCaches()
        {
            // Codex Faz 2 round 2, B2: the public snapshot and the nested pass buffer kept every
            // removed view alive for as long as the registry lived.
            var registry = new ViewRegistry(_em, null);
            var refs = new List<WeakReference>();
            PopulateEveryCacheThenClear(registry, refs, 64);
            for (int i = 0; i < 5; i++) { registry.SyncAll(); registry.ForceSyncAll(); }

            for (int i = 0; i < 3; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
            int alive = 0;
            foreach (var r in refs) if (r.IsAlive) alive++;
            Assert.That(alive, Is.LessThanOrEqualTo(4), "removed views still reachable from the registry");
            GC.KeepAlive(registry);
            registry.Dispose();
        }

        [Test]
        public void ViewRegistry_NestedSyncAllFromAHandler_KeepsTheOuterPassIntact()
        {
            var registry = new ViewRegistry(_em, null);
            var views = new HookView[3];
            for (int i = 0; i < views.Length; i++) views[i] = NewView(registry, out _);
            bool nested = false;
            views[0].OnSync = v =>
            {
                if (nested) return;
                nested = true;
                registry.Unregister(views[1]);
                NewView(registry, out _);
                registry.SyncAll();                // rebuilds the snapshot mid-pass
                _ = registry.AllViews.Count;
            };

            Assert.DoesNotThrow(() => registry.SyncAll());

            // Outer pass: views 0,1,2 once each. Nested pass: 0, 2 and the new view.
            Assert.AreEqual(2, views[0].Syncs);
            Assert.AreEqual(1, views[1].Syncs, "the outer pass still visits the view it started with");
            Assert.AreEqual(2, views[2].Syncs);
            registry.Dispose();
        }
    }
}
