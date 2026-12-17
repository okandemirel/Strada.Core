using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Archetypes;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Strada.Core.ECS.Query;
using Strada.Core.ECS.Reactive;
using Strada.Core.ECS.Storage;
using Unity.Collections;
using Unity.Jobs;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Core
{
    /// <summary>
    /// Batch structural changes (owner decision 3b): AddComponents, RemoveComponents,
    /// DestroyEntities and their by-component forms. Each must leave the world exactly as the
    /// per-entity loop it replaces would: the same members in the same dense order, the same
    /// values, the same entity count and free list, the same reactive notifications, and the
    /// same job-sync rule (only a storage the batch changes waits for its jobs).
    /// </summary>
    [TestFixture]
    public class EntityManagerBatchTests
    {
        private struct Pos : IComponent { public int X; }
        private struct Vel : IComponent { public int X; }
        private struct Tag : IComponent { }

        private struct NoopJob : IJob { public void Execute() { } }

        private readonly List<IDisposable> _owned = new List<IDisposable>();

        [TearDown]
        public void TearDown()
        {
            for (int i = _owned.Count - 1; i >= 0; i--) _owned[i].Dispose();
            _owned.Clear();
        }

        private EntityManager NewManager() { var em = new EntityManager(); _owned.Add(em); return em; }

        private NativeArray<T> Native<T>(T[] items) where T : struct
        {
            var a = new NativeArray<T>(items, Allocator.Persistent);
            _owned.Add(a);
            return a;
        }

        private static int[] Dense<T>(EntityManager em) where T : unmanaged, IComponent
        {
            var storage = em.Store.TryGetStorage<T>();
            if (storage == null) return Array.Empty<int>();
            var result = new int[storage.Count];
            storage.GetEntityIndices(result);
            return result;
        }

        private static int[] Values(EntityManager em, int[] dense)
        {
            var result = new int[dense.Length];
            for (int i = 0; i < dense.Length; i++) result[i] = em.GetComponent<Pos>(em.GetEntity(dense[i])).X;
            return result;
        }

        private static int Version<T>(EntityManager em) where T : unmanaged, IComponent =>
            em.Store.GetOrCreateStorage<T>().GetSparseSet().StructuralVersion;

        /// <summary>Asserts both managers hold the same world, down to the dense order and the next indices issued.</summary>
        private static void AssertSameWorld(EntityManager expected, EntityManager actual, string when)
        {
            Assert.AreEqual(expected.EntityCount, actual.EntityCount, when + ": entity count");
            CollectionAssert.AreEqual(Dense<Pos>(expected), Dense<Pos>(actual), when + ": Pos dense order");
            CollectionAssert.AreEqual(Dense<Vel>(expected), Dense<Vel>(actual), when + ": Vel dense order");
            CollectionAssert.AreEqual(Dense<Tag>(expected), Dense<Tag>(actual), when + ": Tag dense order");
            CollectionAssert.AreEqual(Values(expected, Dense<Pos>(expected)), Values(actual, Dense<Pos>(actual)), when + ": Pos values");
            var listE = new List<int>(); var listA = new List<int>();
            expected.GetAllEntities(listE); actual.GetAllEntities(listA);
            CollectionAssert.AreEqual(listE, listA, when + ": live indices");
        }

        // ── Differential: batch against the per-entity loop ─────────────────────────────

        [Test]
        public void RandomBatches_MatchThePerEntityLoop_IncludingDuplicatesStaleHandlesAndNull()
        {
            var rng = new System.Random(1234);
            var loop = NewManager();
            var batch = NewManager();
            var handles = new List<Entity>();

            for (int round = 0; round < 40; round++)
            {
                // Create a few, the same way on both (creation is not under test).
                int create = rng.Next(0, 30);
                for (int i = 0; i < create; i++)
                {
                    var a = loop.CreateEntity(); var b = batch.CreateEntity();
                    Assert.AreEqual(a, b);
                    handles.Add(a);
                }
                if (handles.Count == 0) continue;

                // A batch of handles: live ones, destroyed ones (stale), repeats and Entity.Null.
                var pick = new Entity[rng.Next(1, 40)];
                for (int i = 0; i < pick.Length; i++)
                {
                    int r = rng.Next(100);
                    pick[i] = r < 5 ? Entity.Null : r < 15 && i > 0 ? pick[i - 1] : handles[rng.Next(handles.Count)];
                }
                var arr = Native(pick);
                var values = new Pos[pick.Length];
                for (int i = 0; i < values.Length; i++) values[i] = new Pos { X = rng.Next(1000) };
                var vals = Native(values);

                string when = $"round {round}";
                switch (rng.Next(6))
                {
                    case 0:
                        for (int i = 0; i < pick.Length; i++) loop.AddComponent(pick[i], values[i]);
                        batch.AddComponents(arr, vals);
                        when += " AddComponents(values)"; break;
                    case 1:
                        for (int i = 0; i < pick.Length; i++) loop.AddComponent(pick[i], new Vel { X = 7 });
                        batch.AddComponents(arr, new Vel { X = 7 });
                        when += " AddComponents(value)"; break;
                    case 2:
                        for (int i = 0; i < pick.Length; i++) loop.AddComponent<Tag>(pick[i]);
                        batch.AddComponents<Tag>(arr);
                        when += " AddComponents(tag)"; break;
                    case 3:
                        for (int i = 0; i < pick.Length; i++) loop.RemoveComponent<Pos>(pick[i]);
                        batch.RemoveComponents<Pos>(arr);
                        when += " RemoveComponents(Pos)"; break;
                    case 4:
                        for (int i = 0; i < pick.Length; i++) loop.RemoveComponent<Tag>(pick[i]);
                        batch.RemoveComponents<Tag>(arr);
                        when += " RemoveComponents(Tag)"; break;
                    default:
                        for (int i = 0; i < pick.Length; i++) loop.DestroyEntity(pick[i]);
                        batch.DestroyEntities(arr);
                        when += " DestroyEntities"; break;
                }
                AssertSameWorld(loop, batch, when);
            }

            // The free lists match too: the next entities issued are identical.
            for (int i = 0; i < 50; i++) Assert.AreEqual(loop.CreateEntity(), batch.CreateEntity(), "recycling order after batches");
        }

        /// <summary>The per-entity loop a by-component batch replaces: every live member of <typeparamref name="TWith"/>, in its dense order at the start.</summary>
        private static List<Entity> LiveHolders<TWith>(EntityManager em) where TWith : unmanaged, IComponent
        {
            var result = new List<Entity>();
            foreach (int index in Dense<TWith>(em))
                if (em.ExistsIndex(index)) result.Add(em.GetEntity(index));
            return result;
        }

        private static int[] VelValues(EntityManager em)
        {
            var dense = Dense<Vel>(em);
            var result = new int[dense.Length];
            var storage = em.Store.TryGetStorage<Vel>();
            for (int i = 0; i < dense.Length; i++) result[i] = storage.Get(dense[i]).X;
            return result;
        }

        private static int[] PosValuesByIndex(EntityManager em)
        {
            // By storage, not by handle: a member on a retired index has no live handle.
            var dense = Dense<Pos>(em);
            var result = new int[dense.Length];
            var storage = em.Store.TryGetStorage<Pos>();
            for (int i = 0; i < dense.Length; i++) result[i] = storage.Get(dense[i]).X;
            return result;
        }

        [Test]
        public void RandomCreateAndByComponentBatches_MatchThePerEntityLoop_IncludingDeadMembersAndGrowth()
        {
            // Every batch path the first differential does not drive: CreateEntities, the
            // by-component add (also with the filter as its own target) and remove, interleaved
            // with handle batches, destroys, and components restored onto retired indices (storage
            // members whose entity is dead). Creation bursts push the entity table, the sparse
            // arrays and the dense arrays past their initial capacities.
            ByComponentDifferential(4321, 300, unverifiedOps: false);
        }

        [Test]
        public void RandomByComponentBatches_WithUnverifiedMembers_MatchThePerEntityLoop()
        {
            // The same differential, plus everything that can leave a storage holding a dead or
            // unmapped member without EntityManager's check (so the next by-component batch must
            // read the members rather than trust them): writes through the writable pointers and
            // the entity slice, adds by bare index through the storage and through the set's own
            // AddRange; and what must keep them trusted: per-entity destroy and re-create between
            // batches, queries and GetSparseSet reads. Clear, RestoreState and restores onto
            // retired indices come from the shared op list.
            ByComponentDifferential(8765, 500, unverifiedOps: true);
        }

        private void ByComponentDifferential(int seed, int rounds, bool unverifiedOps)
        {
            var rng = new System.Random(seed);
            var loop = NewManager();
            var batch = NewManager();
            var handles = new List<Entity>();

            for (int round = 0; round < rounds; round++)
            {
                string when = $"round {round}";
                int op = handles.Count == 0 ? 0 : rng.Next(13);
                // Now and then the whole world: a Clear, or a CaptureState/RestoreState round trip.
                if (handles.Count > 0 && rng.Next(25) == 0) op = 13 + rng.Next(2);
                // No extra draw without them: the plain differential's sequence is unchanged.
                if (unverifiedOps && handles.Count > 0 && rng.Next(3) == 0) op = 15 + rng.Next(5);
                int k = rng.Next(1000);
                switch (op)
                {
                    case 0:
                    {
                        // Plain, with one value array, or with two: the loop is CreateEntity per slot,
                        // then an AddComponent per entity per array, in array order.
                        int n = rng.Next(8) == 0 ? rng.Next(200, 1600) : rng.Next(0, 40);
                        int arrays = rng.Next(3);
                        var created = new NativeArray<Entity>(n, Allocator.Temp);
                        var pos = new NativeArray<Pos>(n, Allocator.Temp);
                        var vel = new NativeArray<Vel>(n, Allocator.Temp);
                        for (int i = 0; i < n; i++) { pos[i] = new Pos { X = rng.Next(1000) }; vel[i] = new Vel { X = rng.Next(1000) }; }
                        if (arrays == 0) batch.CreateEntities(created);
                        else if (arrays == 1) batch.CreateEntities(created, pos);
                        else batch.CreateEntities(created, pos, vel);
                        var made = new Entity[n];
                        for (int i = 0; i < n; i++)
                        {
                            made[i] = loop.CreateEntity();
                            Assert.AreEqual(made[i], created[i], $"{when} CreateEntities slot {i}");
                            handles.Add(made[i]);
                        }
                        if (arrays >= 1) for (int i = 0; i < n; i++) loop.AddComponent(made[i], pos[i]);
                        if (arrays == 2) for (int i = 0; i < n; i++) loop.AddComponent(made[i], vel[i]);
                        created.Dispose(); pos.Dispose(); vel.Dispose();
                        when += $" CreateEntities({n}, {arrays} value arrays)"; break;
                    }
                    case 1:
                        foreach (var e in LiveHolders<Pos>(loop)) loop.AddComponent<Tag>(e);
                        batch.AddComponentToAllWith<Pos, Tag>();
                        when += " AddComponentToAllWith<Pos, Tag>"; break;
                    case 2:
                        foreach (var e in LiveHolders<Tag>(loop)) loop.AddComponent(e, new Vel { X = k });
                        batch.AddComponentToAllWith<Tag, Vel>(new Vel { X = k });
                        when += " AddComponentToAllWith<Tag, Vel>"; break;
                    case 3:
                        foreach (var e in LiveHolders<Vel>(loop)) loop.AddComponent(e, new Pos { X = k });
                        batch.AddComponentToAllWith<Vel, Pos>(new Pos { X = k });
                        when += " AddComponentToAllWith<Vel, Pos>"; break;
                    case 4:
                        foreach (var e in LiveHolders<Pos>(loop)) loop.AddComponent(e, new Pos { X = k });
                        batch.AddComponentToAllWith<Pos, Pos>(new Pos { X = k });
                        when += " AddComponentToAllWith<Pos, Pos>"; break;
                    case 5:
                        foreach (var e in LiveHolders<Tag>(loop)) loop.RemoveComponent<Tag>(e);
                        batch.RemoveComponentFromAll<Tag>();
                        when += " RemoveComponentFromAll<Tag>"; break;
                    case 6:
                        foreach (var e in LiveHolders<Pos>(loop)) loop.RemoveComponent<Pos>(e);
                        batch.RemoveComponentFromAll<Pos>();
                        when += " RemoveComponentFromAll<Pos>"; break;
                    case 7:
                    case 8:
                    case 9:
                    case 10:
                    {
                        // Handle batches, sometimes large, with stale handles, repeats and Null.
                        int n = rng.Next(4) == 0 ? rng.Next(100, 900) : rng.Next(1, 40);
                        var pick = new Entity[n];
                        for (int i = 0; i < n; i++)
                        {
                            int r = rng.Next(100);
                            pick[i] = r < 5 ? Entity.Null : r < 15 && i > 0 ? pick[i - 1] : handles[rng.Next(handles.Count)];
                        }
                        var arr = Native(pick);
                        if (op == 7)
                        {
                            var values = new Pos[n];
                            for (int i = 0; i < n; i++) values[i] = new Pos { X = rng.Next(1000) };
                            for (int i = 0; i < n; i++) loop.AddComponent(pick[i], values[i]);
                            batch.AddComponents(arr, Native(values));
                            when += " AddComponents(values)";
                        }
                        else if (op == 8)
                        {
                            for (int i = 0; i < n; i++) loop.AddComponent(pick[i], new Vel { X = k });
                            batch.AddComponents(arr, new Vel { X = k });
                            when += " AddComponents(value)";
                        }
                        else if (op == 9)
                        {
                            for (int i = 0; i < n; i++) loop.AddComponent<Tag>(pick[i]);
                            batch.AddComponents<Tag>(arr);
                            when += " AddComponents(tag)";
                        }
                        else
                        {
                            for (int i = 0; i < n; i++) loop.DestroyEntity(pick[i]);
                            batch.DestroyEntities(arr);
                            when += " DestroyEntities";
                        }
                        break;
                    }
                    case 11:
                    {
                        // A component restored onto a retired index: a member with no live entity.
                        var h = handles[rng.Next(handles.Count)];
                        if (loop.ExistsIndex(h.Index)) { when += " (no retired index picked)"; break; }
                        var type = rng.Next(2) == 0 ? typeof(Pos) : typeof(Tag);
                        object value = type == typeof(Pos) ? (object)new Pos { X = k } : new Tag();
                        Assert.IsTrue(loop.Store.RestoreComponentBoxed(h.Index, type, value, out var e1), e1);
                        Assert.IsTrue(batch.Store.RestoreComponentBoxed(h.Index, type, value, out var e2), e2);
                        when += $" restore {type.Name} onto retired {h.Index}"; break;
                    }
                    case 13:
                        loop.Clear();
                        batch.Clear();
                        when += " Clear"; break;
                    case 14:
                    {
                        foreach (var em in new[] { loop, batch })
                        {
                            em.CaptureState(out int next, out int[] activeIndices, out int[] versions);
                            em.RestoreState(next, activeIndices, versions);
                        }
                        when += " CaptureState/RestoreState"; break;
                    }
                    case 15:
                    {
                        // A member moved onto a retired index by raw writes: still exact, now dead.
                        bool tag = rng.Next(2) == 0, viaSlice = rng.Next(2) == 0;
                        int count = tag ? Dense<Tag>(loop).Length : Dense<Pos>(loop).Length;
                        int r = RetiredNonMember(loop, handles, rng, tag);
                        if (count == 0 || r < 0) { when += " (no raw move)"; break; }
                        int p = rng.Next(count);
                        foreach (var em in new[] { loop, batch })
                            if (tag) MoveMemberRaw<Tag>(em, p, r, viaSlice); else MoveMemberRaw<Pos>(em, p, r, viaSlice);
                        when += $" raw move of {(tag ? "Tag" : "Pos")} slot {p} onto retired {r} via {(viaSlice ? "GetEntitySlice" : "GetDenseEntityPtr")}"; break;
                    }
                    case 16:
                    {
                        // ComponentStorage.Add by bare index, onto a retired index.
                        bool tag = rng.Next(2) == 0;
                        int r = RetiredNonMember(loop, handles, rng, tag);
                        if (r < 0) { when += " (no retired index)"; break; }
                        foreach (var em in new[] { loop, batch })
                            if (tag) em.Store.GetOrCreateStorage<Tag>().Add(r, new Tag());
                            else em.Store.GetOrCreateStorage<Pos>().Add(r, new Pos { X = k });
                        when += $" storage Add of {(tag ? "Tag" : "Pos")} onto retired {r}"; break;
                    }
                    case 17:
                    {
                        // The set's own AddRange: a retired index and a live one.
                        int r = RetiredNonMember(loop, handles, rng, tag: false);
                        var liveOne = handles[rng.Next(handles.Count)];
                        if (r < 0 || !loop.Exists(liveOne)) { when += " (no AddRange)"; break; }
                        foreach (var em in new[] { loop, batch })
                        {
                            var indices = new NativeArray<int>(new[] { r, liveOne.Index }, Allocator.Temp);
                            var values = new NativeArray<Pos>(new[] { new Pos { X = k }, new Pos { X = k + 1 } }, Allocator.Temp);
                            em.Store.GetOrCreateStorage<Pos>().GetSparseSet().AddRange(indices, values);
                            indices.Dispose(); values.Dispose();
                        }
                        when += $" SparseSet.AddRange of Pos onto retired {r} and live {liveOne.Index}"; break;
                    }
                    case 18:
                    {
                        // One holder destroyed and one created per entity, between batches: the
                        // membership changes, but only through checked paths.
                        var holders = LiveHolders<Pos>(loop);
                        if (holders.Count == 0) { when += " (no holder to replace)"; break; }
                        var victim = holders[rng.Next(holders.Count)];
                        foreach (var em in new[] { loop, batch })
                        {
                            em.DestroyEntity(victim);
                            var e = em.CreateEntity();
                            em.AddComponent(e, new Pos { X = k });
                            if (em == loop) handles.Add(e);
                        }
                        when += $" replace holder {victim}"; break;
                    }
                    case 19:
                        // Reads: queries over Pos and Vel, which must leave the members trusted, and a
                        // GetSparseSet that writes nothing but still marks the Tag storage unverified
                        // (it hands the set out writable), so the next batch over Tag reads its members.
                        foreach (var em in new[] { loop, batch })
                        {
                            int seen = 0;
                            em.ForEach<Pos>((int e, ref Pos c) => seen++);
                            em.ForEach<Pos, Vel>((int e, ref Pos c, ref Vel v) => seen++);
                            if (em.Store.TryGetStorage<Tag>() != null) seen += em.Store.TryGetStorage<Tag>().GetSparseSet().Count;
                        }
                        when += " queries and a GetSparseSet read"; break;
                    default:
                        foreach (var e in LiveHolders<Vel>(loop)) loop.RemoveComponent<Vel>(e);
                        batch.RemoveComponentFromAll<Vel>();
                        when += " RemoveComponentFromAll<Vel>"; break;
                }
                Assert.AreEqual(loop.EntityCount, batch.EntityCount, when + ": entity count");
                CollectionAssert.AreEqual(Dense<Pos>(loop), Dense<Pos>(batch), when + ": Pos dense order");
                CollectionAssert.AreEqual(Dense<Vel>(loop), Dense<Vel>(batch), when + ": Vel dense order");
                CollectionAssert.AreEqual(Dense<Tag>(loop), Dense<Tag>(batch), when + ": Tag dense order");
                CollectionAssert.AreEqual(PosValuesByIndex(loop), PosValuesByIndex(batch), when + ": Pos values");
                CollectionAssert.AreEqual(VelValues(loop), VelValues(batch), when + ": Vel values");
                var listE = new List<int>(); var listA = new List<int>();
                loop.GetAllEntities(listE); batch.GetAllEntities(listA);
                CollectionAssert.AreEqual(listE, listA, when + ": live indices");
                // Membership by index, members and non-members alike: a stale sparse entry left
                // behind would show here as a non-member that Contains reports.
                int top = 0;
                foreach (var h in handles) if (h.Index > top) top = h.Index;
                for (int index = 0; index <= top + 2; index++)
                {
                    Assert.AreEqual(Holds<Pos>(loop, index), Holds<Pos>(batch, index), $"{when}: Pos membership of index {index}");
                    Assert.AreEqual(Holds<Vel>(loop, index), Holds<Vel>(batch, index), $"{when}: Vel membership of index {index}");
                    Assert.AreEqual(Holds<Tag>(loop, index), Holds<Tag>(batch, index), $"{when}: Tag membership of index {index}");
                }
                foreach (var h in handles)
                {
                    Assert.AreEqual(loop.HasComponent<Pos>(h), batch.HasComponent<Pos>(h), $"{when}: HasComponent<Pos>({h})");
                    Assert.AreEqual(loop.HasComponent<Tag>(h), batch.HasComponent<Tag>(h), $"{when}: HasComponent<Tag>({h})");
                }
            }

            for (int i = 0; i < 50; i++) Assert.AreEqual(loop.CreateEntity(), batch.CreateEntity(), "recycling order after batches");
        }

        private static bool Holds<T>(EntityManager em, int index) where T : unmanaged, IComponent
        {
            var storage = em.Store.TryGetStorage<T>();
            return storage != null && storage.Contains(index);
        }

        /// <summary>A retired index (a handle's, no live entity) that the Pos or Tag storage does not hold and can address without growing; -1 when there is none.</summary>
        private static int RetiredNonMember(EntityManager em, List<Entity> handles, System.Random rng, bool tag)
        {
            int start = rng.Next(handles.Count);
            for (int i = 0; i < handles.Count; i++)
            {
                int r = handles[(start + i) % handles.Count].Index;
                if (r <= 0 || em.ExistsIndex(r)) continue;
                if (tag ? Holds<Tag>(em, r) : Holds<Pos>(em, r)) continue;
                int capacity = tag ? SparseCapacity<Tag>(em) : SparseCapacity<Pos>(em);
                if (r < capacity) return r;
            }
            return -1;
        }

        private static int SparseCapacity<T>(EntityManager em) where T : unmanaged, IComponent
        {
            var storage = em.Store.TryGetStorage<T>();
            return storage == null ? 0 : storage.GetSparseSet().SparseCapacity;
        }

        /// <summary>
        /// Moves the member in dense slot <paramref name="slot"/> onto index <paramref name="to"/> by raw
        /// writes through the set's writable accessors, keeping the sparse array the dense one's inverse.
        /// </summary>
        private static unsafe void MoveMemberRaw<T>(EntityManager em, int slot, int to, bool viaSlice) where T : unmanaged, IComponent
        {
            ref var set = ref em.Store.TryGetStorage<T>().GetSparseSet();
            int* sparse = set.GetSparsePtr();
            int from;
            if (viaSlice) { var slice = set.GetEntitySlice(); from = slice[slot]; slice[slot] = to; }
            else { int* dense = set.GetDenseEntityPtr(); from = dense[slot]; dense[slot] = to; }
            sparse[from] = -1;
            sparse[to] = slot;
        }

        private static int FullChecks<T>(EntityManager em) where T : unmanaged, IComponent
        {
            var storage = em.Store.TryGetStorage<T>();
            if (storage == null) return 0;
            // Internal (no InternalsVisibleTo for tests): read as the _handleBuffersMade test reads its counter.
            var field = typeof(ComponentStorage<T>).GetField("_fullChecks", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(field, "ComponentStorage<T>._fullChecks not found");
            return (int)field.GetValue(storage);
        }

        // ── Trusted members: no per-member check unless something unchecked touched them ───

        [Test]
        public void ByComponentBatches_ReadNoMember_WhileOnlyEntityManagerChangesTheMembers()
        {
            // Destroys, re-creates, per-entity and batch adds and removes, queries, jobs, Clear and
            // RestoreState: every member stays a live entity by construction, so neither batch ever
            // reads the members. The tag lands on exactly the live holders each time.
            var em = NewManager();
            var es = new List<Entity>();
            for (int i = 0; i < 300; i++) { var e = em.CreateEntity(); em.AddComponent(e, new Pos { X = i }); es.Add(e); }
            var created = new NativeArray<Entity>(200, Allocator.Temp);
            var values = new NativeArray<Pos>(200, Allocator.Temp);
            em.CreateEntities(created, values);
            em.AddComponents(created, new Vel { X = 1 });
            created.Dispose(); values.Dispose();

            void BatchesFindTheHolders(string when)
            {
                em.AddComponentToAllWith<Pos, Tag>();
                Assert.AreEqual(LiveHolders<Pos>(em).Count, em.Store.TryGetStorage<Tag>().Count, when + ": tagged");
                foreach (var h in LiveHolders<Pos>(em)) Assert.IsTrue(em.HasComponent<Tag>(h), $"{when}: {h} untagged");
                em.RemoveComponentFromAll<Tag>();
                Assert.AreEqual(0, em.Store.TryGetStorage<Tag>().Count, when + ": stripped");
                Assert.AreEqual(0, FullChecks<Pos>(em), when + ": Pos members were read");
                Assert.AreEqual(0, FullChecks<Tag>(em), when + ": Tag members were read");
            }

            BatchesFindTheHolders("start");
            for (int round = 0; round < 5; round++)
            {
                em.DestroyEntity(es[round * 7]);
                var e = em.CreateEntity(); em.AddComponent(e, new Pos { X = -round }); es[round * 7] = e;
                BatchesFindTheHolders($"replace {round}");
            }
            em.DestroyEntities(Native(new[] { es[1], es[2], es[3] }));
            em.RemoveComponents<Pos>(Native(new[] { es[10], es[11] }));
            em.AddComponents(Native(new[] { es[10] }), new Pos { X = 5 });
            BatchesFindTheHolders("handle batches");
            int seen = 0;
            em.ForEach<Pos>((int e, ref Pos p) => seen++);
            em.ForEach<Pos, Vel>((int e, ref Pos p, ref Vel v) => seen++);
            BatchesFindTheHolders("queries");
            Assert.Greater(seen, 0);

            // Jobs over a pair of storages that differ (so the job reads the sparse arrays too).
            var counters = new List<Entity>();
            for (int i = 0; i < 40; i++) { var e = em.CreateEntity(); em.AddComponent(e, new Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter()); counters.Add(e); }
            for (int i = 0; i < 40; i += 2) em.AddComponent(counters[i], new Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other());
            em.ScheduleParallel<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddBoth,
                Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Counter,
                Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other>(new Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.AddBoth()).Complete();
            em.AddComponentToAllWith<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other, Tag>();
            Assert.AreEqual(20, em.Store.TryGetStorage<Tag>().Count);
            Assert.AreEqual(0, FullChecks<Strada.Core.Tests.Tests.Runtime.ECS.Jobs.AotJobRegistrationTests.Other>(em), "a job read the members through a writable pointer");
            em.RemoveComponentFromAll<Tag>();
            BatchesFindTheHolders("jobs");

            em.CaptureState(out int next, out int[] active, out int[] versions);
            em.RestoreState(next, active, versions);
            // RestoreState empties every storage; give the restored live entities Pos again, as a
            // snapshot restore would, so the step has holders to compare.
            var restored = new List<int>();
            em.GetAllEntities(restored);
            Assert.Greater(restored.Count, 0, "fixture: entities survive the round trip");
            foreach (int index in restored) em.AddComponent(em.GetEntity(index), new Pos { X = index });
            Assert.AreEqual(restored.Count, LiveHolders<Pos>(em).Count);
            BatchesFindTheHolders("RestoreState");
            em.Clear();
            for (int i = 0; i < 50; i++) em.AddComponent(em.CreateEntity(), new Pos { X = i });
            BatchesFindTheHolders("Clear");

            // A restore onto a live entity is an add by bare index: the next batch reads the
            // members once, then trusts them again.
            var live = LiveHolders<Pos>(em)[3];
            Assert.IsTrue(em.Store.RestoreComponentBoxed(live.Index, typeof(Tag), new Tag(), out var error), error);
            em.RemoveComponentFromAll<Tag>();   // unverified: the slow path, which does not verify
            em.AddComponentToAllWith<Pos, Tag>();
            Assert.AreEqual(1, FullChecks<Tag>(em), "the restored-onto storage is read once");
            em.RemoveComponentFromAll<Tag>();
            em.AddComponentToAllWith<Pos, Tag>();
            Assert.AreEqual(1, FullChecks<Tag>(em), "and trusted again after that");
            Assert.AreEqual(LiveHolders<Pos>(em).Count, em.Store.TryGetStorage<Tag>().Count);
        }

        // Each writable route to a set, used through a reference taken BEFORE a batch read the
        // members and lowered the flag, so only the route's own marking can make the next batch
        // read them again. The loop world gets the same write; the batch must match the loop.

        private const int Retired = 41;

        private (EntityManager loop, EntityManager batch) TwoWorldsWithPosHolders()
        {
            var loop = NewManager();
            var batch = NewManager();
            foreach (var em in new[] { loop, batch })
            {
                for (int i = 0; i < 40; i++) em.AddComponent(em.CreateEntity(), new Pos { X = i });
                em.DestroyEntity(em.CreateEntity());
                Assert.IsFalse(em.ExistsIndex(Retired), "fixture: index 41 is retired");
            }
            return (loop, batch);
        }

        /// <summary>A batch that reads the Pos members (they were marked by GetSparseSet) and so trusts them again.</summary>
        private static void BatchVerifiesPos(EntityManager batch)
        {
            batch.AddComponentToAllWith<Pos, Tag>();
            batch.RemoveComponentFromAll<Tag>();
            Assert.AreEqual(1, FullChecks<Pos>(batch), "fixture: the batch read the Pos members once");
        }

        private static void AssertTagBatchMatchesLoop(EntityManager loop, EntityManager batch, string what)
        {
            foreach (var e in LiveHolders<Pos>(loop)) loop.AddComponent<Tag>(e);
            batch.AddComponentToAllWith<Pos, Tag>();
            CollectionAssert.AreEqual(Dense<Tag>(loop), Dense<Tag>(batch), what + ": Tag dense order");
            for (int index = 0; index < 50; index++)
                Assert.AreEqual(Holds<Tag>(loop, index), Holds<Tag>(batch, index), $"{what}: Tag membership of index {index}");
        }

        [Test]
        public unsafe void ARetainedSet_WrittenThroughGetDenseEntityPtr_AfterABatch_IsSeen()
        {
            var (loop, batch) = TwoWorldsWithPosHolders();
            ref var set = ref batch.Store.TryGetStorage<Pos>().GetSparseSet();
            BatchVerifiesPos(batch);
            set.GetDenseEntityPtr()[5] = Retired;   // dense only: a dead member the sparse array does not map
            loop.Store.TryGetStorage<Pos>().GetSparseSet().GetDenseEntityPtr()[5] = Retired;
            AssertTagBatchMatchesLoop(loop, batch, "GetDenseEntityPtr");
        }

        [Test]
        public void ARetainedSet_WrittenThroughGetEntitySlice_AfterABatch_IsSeen()
        {
            var (loop, batch) = TwoWorldsWithPosHolders();
            ref var set = ref batch.Store.TryGetStorage<Pos>().GetSparseSet();
            BatchVerifiesPos(batch);
            var slice = set.GetEntitySlice();
            slice[5] = Retired;
            var loopSlice = loop.Store.TryGetStorage<Pos>().GetSparseSet().GetEntitySlice();
            loopSlice[5] = Retired;
            AssertTagBatchMatchesLoop(loop, batch, "GetEntitySlice");
        }

        [Test]
        public unsafe void ARetainedSet_WrittenThroughGetSparsePtr_AfterABatch_IsSeen()
        {
            var (loop, batch) = TwoWorldsWithPosHolders();
            ref var set = ref batch.Store.TryGetStorage<Pos>().GetSparseSet();
            BatchVerifiesPos(batch);
            set.GetSparsePtr()[Retired] = 5;   // a stray entry: the retired index maps to another member's slot
            loop.Store.TryGetStorage<Pos>().GetSparseSet().GetSparsePtr()[Retired] = 5;
            AssertTagBatchMatchesLoop(loop, batch, "GetSparsePtr");
        }

        [Test]
        public void ARetainedSet_AddedToByIndex_AfterABatch_IsSeen()
        {
            var (loop, batch) = TwoWorldsWithPosHolders();
            ref var set = ref batch.Store.TryGetStorage<Pos>().GetSparseSet();
            BatchVerifiesPos(batch);
            set.Add(Retired, new Pos { X = 1 });
            loop.Store.TryGetStorage<Pos>().GetSparseSet().Add(Retired, new Pos { X = 1 });
            AssertTagBatchMatchesLoop(loop, batch, "SparseSet.Add");
        }

        [Test]
        public void ARetainedSet_AddedToByAddRange_AfterABatch_IsSeen()
        {
            var (loop, batch) = TwoWorldsWithPosHolders();
            ref var set = ref batch.Store.TryGetStorage<Pos>().GetSparseSet();
            BatchVerifiesPos(batch);
            var indices = Native(new[] { Retired });
            var values = Native(new[] { new Pos { X = 1 } });
            set.AddRange(indices, values);
            loop.Store.TryGetStorage<Pos>().GetSparseSet().AddRange(indices, values);
            AssertTagBatchMatchesLoop(loop, batch, "SparseSet.AddRange");
        }

        [Test]
        public unsafe void ACopyOfTheSet_WrittenThrough_IsSeen()
        {
            // A copy's own marking stays on the copy; GetSparseSet marking the storage's set is what
            // makes the next batch read the members.
            var (loop, batch) = TwoWorldsWithPosHolders();
            batch.AddComponentToAllWith<Pos, Tag>();
            batch.RemoveComponentFromAll<Tag>();
            var copy = batch.Store.TryGetStorage<Pos>().GetSparseSet();
            copy.GetDenseEntityPtr()[5] = Retired;
            var loopCopy = loop.Store.TryGetStorage<Pos>().GetSparseSet();
            loopCopy.GetDenseEntityPtr()[5] = Retired;
            AssertTagBatchMatchesLoop(loop, batch, "a copy of the set");
        }

        /// <summary>A storage whose Remove fails while armed, part-way through a batch destroy's walk of the storages.</summary>
        private sealed class ThrowingRemoveStorage : IComponentStorage
        {
            public readonly HashSet<int> Members = new HashSet<int>();
            public bool Armed = true;
            public bool Contains(int entityIndex) => Members.Contains(entityIndex);
            public bool Remove(int entityIndex) { if (Armed && Members.Contains(entityIndex)) throw new InvalidOperationException("injected removal failure"); return Members.Remove(entityIndex); }
            public void Clear() => Members.Clear();
            public int Count => Members.Count;
            public IReadOnlyList<int> GetEntityIndices() => new List<int>(Members);
            public long AllocatedBytes => 0;
            public void CompletePendingJobs() { }
            public void Dispose() { }
        }

        [Test]
        public void ABatchDestroyThatFailsPartWay_LeavesNoStorageTrusted()
        {
            // RetireIndices retires the entities before it walks the storages. A storage that throws
            // stops the walk, so a storage after it keeps members whose entities are dead; the next
            // by-component batch must read them, not trust them.
            var em = NewManager();
            var field = typeof(ComponentStore).GetField("_storages", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(field, "ComponentStore._storages not found");
            var storages = (Dictionary<Type, IComponentStorage>)field.GetValue(em.Store);
            var throwing = new ThrowingRemoveStorage();
            storages[typeof(Failing)] = throwing;   // first in the walk: the Pos storage is made after it
            var es = new Entity[30];
            for (int i = 0; i < es.Length; i++) { es[i] = em.CreateEntity(); em.AddComponent(es[i], new Pos { X = i }); }
            throwing.Members.Add(es[0].Index);
            try
            {
                Assert.Throws<InvalidOperationException>(() => em.DestroyEntities(Native(new[] { es[0], es[1], es[2] })));
            }
            finally { throwing.Armed = false; }
            Assert.IsFalse(em.ExistsIndex(es[1].Index), "fixture: the batch retired the entities before it failed");
            Assert.IsTrue(em.Store.TryGetStorage<Pos>().Contains(es[1].Index), "fixture: the walk stopped before the Pos storage");

            em.AddComponentToAllWith<Pos, Tag>();

            var tags = em.Store.TryGetStorage<Tag>();
            Assert.AreEqual(27, tags.Count, "only the live holders are tagged");
            for (int i = 0; i < 3; i++) Assert.IsFalse(tags.Contains(es[i].Index), $"dead entity {i} was tagged");
        }

        [Test]
        public void AddComponentToAllWith_AfterTheBlockCopyPath_StillSkipsAMemberRestoredOntoARetiredIndex()
        {
            // The first two batches establish "every Pos member is live" (and use the block copy);
            // the restore onto a retired index afterwards must invalidate that, or the third batch
            // copies the dead member into the tag storage.
            var em = NewManager();
            var es = new Entity[20];
            for (int i = 0; i < es.Length; i++) { es[i] = em.CreateEntity(); if (i != 7) em.AddComponent(es[i], new Pos { X = i }); }
            em.AddComponentToAllWith<Pos, Tag>();
            em.RemoveComponentFromAll<Tag>();
            Assert.AreEqual(0, em.Store.TryGetStorage<Tag>().Count);

            em.DestroyEntity(es[7]);   // held no Pos: the Pos storage does not change
            Assert.IsTrue(em.Store.RestoreComponentBoxed(es[7].Index, typeof(Pos), new Pos { X = 70 }, out var error), error);

            em.AddComponentToAllWith<Pos, Tag>();

            Assert.AreEqual(19, em.Store.TryGetStorage<Tag>().Count, "only the live holders are tagged");
            var recycled = em.CreateEntity();
            Assert.AreEqual(es[7].Index, recycled.Index, "fixture: the dead index is recycled");
            Assert.IsFalse(em.HasComponent<Tag>(recycled), "the recycled entity inherited a tag");
        }

        [Test]
        public void AddComponentToAllWith_LargeBatch_SkipsADeadMember_AndKeepsAddingAfterIt()
        {
            // Large enough for the kernel path, with the dead member in the middle of the dense
            // order, so the kernel itself meets it after a long run. (A dead member also rules out
            // the block copy.)
            var em = NewManager();
            var es = new Entity[200];
            for (int i = 0; i < es.Length; i++) es[i] = em.CreateEntity();
            for (int i = 0; i < 120; i++) em.AddComponent(es[i], new Pos { X = i });
            em.DestroyEntity(es[120]);
            Assert.IsTrue(em.Store.RestoreComponentBoxed(es[120].Index, typeof(Pos), new Pos { X = 1 }, out var error), error);
            for (int i = 121; i < es.Length; i++) em.AddComponent(es[i], new Pos { X = i });

            em.AddComponentToAllWith<Pos, Tag>();

            Assert.AreEqual(199, em.Store.TryGetStorage<Tag>().Count);
            Assert.IsFalse(em.Store.TryGetStorage<Tag>().Contains(es[120].Index), "the dead member was tagged");
            for (int i = 0; i < es.Length; i++) if (i != 120) Assert.IsTrue(em.HasComponent<Tag>(es[i]), $"entity {i}");
        }

        [Test]
        public void RemoveComponentFromAll_AfterTheBlockCopyPath_StillLeavesAMemberRestoredOntoARetiredIndex()
        {
            var em = NewManager();
            var es = new Entity[20];
            for (int i = 0; i < es.Length; i++) { es[i] = em.CreateEntity(); em.AddComponent(es[i], new Pos { X = i }); }
            var spare = em.CreateEntity();
            em.AddComponentToAllWith<Pos, Tag>();   // the tag storage is now known to be all live
            em.DestroyEntity(spare);                // held no tag: the tag storage does not change
            Assert.IsTrue(em.Store.RestoreComponentBoxed(spare.Index, typeof(Tag), new Tag(), out var error), error);

            em.RemoveComponentFromAll<Tag>();

            Assert.AreEqual(1, em.Store.TryGetStorage<Tag>().Count, "the dead member stays, as in the per-entity loop");
            Assert.IsTrue(em.Store.TryGetStorage<Tag>().Contains(spare.Index));
            for (int i = 0; i < es.Length; i++) Assert.IsFalse(em.HasComponent<Tag>(es[i]), $"entity {i}");
        }

        [Test]
        public void CreateEntitiesWithComponents_LengthMismatch_Throws_AndCreatesNothing()
        {
            var em = NewManager();
            var entities = Native(new Entity[3]);
            var three = Native(new[] { new Pos { X = 1 }, new Pos { X = 2 }, new Pos { X = 3 } });
            var two = Native(new[] { new Vel(), new Vel() });

            Assert.Throws<ArgumentException>(() => em.CreateEntities(entities, Native(new[] { new Pos() })));
            Assert.Throws<ArgumentException>(() => em.CreateEntities(entities, three, two));

            Assert.AreEqual(0, em.EntityCount);
            Assert.IsNull(em.Store.TryGetStorage<Pos>(), "no storage either");
            Assert.AreEqual(new Entity(1, 1), em.CreateEntity(), "the index space is untouched");
        }

        [Test]
        public void CreateEntitiesWithComponents_TheSameTypeTwice_TheSecondArrayWins_AsTheLoopDoes()
        {
            var em = NewManager();
            // Large enough for the kernel path (a batch of a handful takes the plain loop).
            const int N = 100;
            var entities = Native(new Entity[N]);
            var a = new Pos[N]; var b = new Pos[N];
            for (int i = 0; i < N; i++) { a[i] = new Pos { X = i + 1 }; b[i] = new Pos { X = (i + 1) * 10 }; }
            var first = Native(a);
            var second = Native(b);

            em.CreateEntities(entities, first, second);

            Assert.AreEqual(N, em.Store.TryGetStorage<Pos>().Count);
            for (int i = 0; i < N; i++) Assert.AreEqual((i + 1) * 10, em.GetComponent<Pos>(entities[i]).X);
        }

        [Test]
        public void CreateEntities_FromAFreeListLongerThanTheBatch_PopsFromTheEndAsCreateEntityDoes()
        {
            var loop = NewManager();
            var batch = NewManager();
            var es = new Entity[40];
            foreach (var em in new[] { loop, batch })
            {
                for (int i = 0; i < es.Length; i++) es[i] = em.CreateEntity();
                for (int i = 0; i < es.Length; i += 3) em.DestroyEntity(es[i]);
            }
            // 14 indices on the free list; a batch of 10 is past the small-batch loop, so the
            // kernel pops them, from the end, as CreateEntity would.
            var created = new NativeArray<Entity>(10, Allocator.Temp);
            batch.CreateEntities(created);
            for (int i = 0; i < created.Length; i++) Assert.AreEqual(loop.CreateEntity(), created[i], $"slot {i}");
            created.Dispose();
            Assert.AreEqual(loop.EntityCount, batch.EntityCount);
            for (int i = 0; i < 20; i++) Assert.AreEqual(loop.CreateEntity(), batch.CreateEntity(), "the rest of the free list, then fresh indices");
        }

        // ── Add ─────────────────────────────────────────────────────────────────────────

        [Test]
        public void AddComponents_ZeroSizeTag_ReachesEveryLiveEntity_AndSkipsDeadOnes()
        {
            var em = NewManager();
            var es = new Entity[100];
            for (int i = 0; i < es.Length; i++) es[i] = em.CreateEntity();
            em.DestroyEntity(es[3]);

            em.AddComponents<Tag>(Native(es));

            for (int i = 0; i < es.Length; i++)
                Assert.AreEqual(i != 3, em.HasComponent<Tag>(es[i]), $"entity {i}");
            Assert.AreEqual(99, em.Store.TryGetStorage<Tag>().Count);
        }

        [Test]
        public void AddComponents_ParallelValues_LengthMismatch_Throws_AndChangesNothing()
        {
            var em = NewManager();
            var es = Native(new[] { em.CreateEntity(), em.CreateEntity() });
            var one = Native(new[] { new Pos { X = 1 } });

            Assert.Throws<ArgumentException>(() => em.AddComponents(es, one));
            Assert.IsFalse(em.HasComponent<Pos>(es[0]));
        }

        [Test]
        public void AddComponents_BumpsTheStructuralVersionOnce_WhenMembershipChanges_AndNotForOverwrites()
        {
            var em = NewManager();
            var es = new Entity[64];
            for (int i = 0; i < es.Length; i++) es[i] = em.CreateEntity();
            var arr = Native(es);
            em.AddComponent(es[0], new Pos());   // the storage exists, capacity is the default
            int before = Version<Pos>(em);

            em.AddComponents(arr, new Pos { X = 5 });
            int afterAdd = Version<Pos>(em);
            Assert.Greater(afterAdd, before, "an append is a structural change");
            Assert.LessOrEqual(afterAdd - before, 3, "one bump for the batch (plus at most one per array growth), not one per entity");

            em.AddComponents(arr, new Pos { X = 6 });
            Assert.AreEqual(afterAdd, Version<Pos>(em), "overwriting existing components is not a structural change");
            Assert.AreEqual(6, em.GetComponent<Pos>(es[63]).X);
        }

        [Test]
        public void AddComponentToAllWith_AddsToExactlyTheEntitiesHoldingTheFilter()
        {
            var em = NewManager();
            var with = new List<Entity>();
            var without = new List<Entity>();
            for (int i = 0; i < 50; i++)
            {
                var e = em.CreateEntity();
                if (i % 3 == 0) { em.AddComponent(e, new Pos { X = i }); with.Add(e); }
                else without.Add(e);
            }

            em.AddComponentToAllWith<Pos, Tag>();
            em.AddComponentToAllWith<Pos, Vel>(new Vel { X = 9 });

            foreach (var e in with) { Assert.IsTrue(em.HasComponent<Tag>(e)); Assert.AreEqual(9, em.GetComponent<Vel>(e).X); }
            foreach (var e in without) { Assert.IsFalse(em.HasComponent<Tag>(e)); Assert.IsFalse(em.HasComponent<Vel>(e)); }
        }

        [Test]
        public void AddComponents_OverwritingMoreMembersThanTheSpareCapacity_IsNotAStructuralChange()
        {
            // Pre-sizing counts only entities that are not yet members: an overwrite-only batch
            // larger than the spare dense capacity must neither grow nor bump, as the loop would not.
            var em = NewManager();
            var es = new Entity[200];
            for (int i = 0; i < es.Length; i++) { es[i] = em.CreateEntity(); em.AddComponent(es[i], new Pos { X = i }); }
            int before = Version<Pos>(em);

            em.AddComponents(Native(es), new Pos { X = 7 });

            Assert.AreEqual(before, Version<Pos>(em));
            Assert.AreEqual(7, em.GetComponent<Pos>(es[199]).X);
        }

        [Test]
        public void AddComponentToAllWith_TheFilterItself_OverwritesInPlace()
        {
            var em = NewManager();
            var with = new List<Entity>();
            for (int i = 0; i < 20; i++)
            {
                var e = em.CreateEntity();
                if (i % 2 == 0) { em.AddComponent(e, new Pos { X = i }); with.Add(e); }
            }
            var order = Dense<Pos>(em);
            int before = Version<Pos>(em);

            em.AddComponentToAllWith<Pos, Pos>(new Pos { X = 3 });

            CollectionAssert.AreEqual(order, Dense<Pos>(em), "the same members in the same order");
            Assert.AreEqual(before, Version<Pos>(em));
            foreach (var e in with) Assert.AreEqual(3, em.GetComponent<Pos>(e).X);
        }

        [Test]
        public void AddComponents_PastTheSparseCeiling_AddsTheValidPrefix_ThenThrows_AsTheLoopDoes()
        {
            // The loop adds to the first entity, then throws on the one whose index the sparse
            // array cannot reach; the batch must not lose that first add (review #1).
            var em = NewManager();
            const int Ceiling = 1_048_576;   // SparseSet.MaxSparseCapacity
            var all = new NativeArray<Entity>(Ceiling, Allocator.Persistent);
            _owned.Add(all);
            em.CreateEntities(all);
            var small = all[2];
            var big = all[Ceiling - 1];
            Assert.AreEqual(Ceiling, big.Index, "fixture: the last entity's index is the ceiling itself");

            Assert.Throws<InvalidOperationException>(() => em.AddComponents(Native(new[] { small, big }), new Pos { X = 4 }));

            Assert.IsTrue(em.HasComponent<Pos>(small), "the valid prefix is added, as the loop adds it");
            Assert.AreEqual(4, em.GetComponent<Pos>(small).X);
        }

        [Test]
        public void AddComponentToAllWith_SkipsAMemberWhoseEntityIsDead()
        {
            // A component restored onto a retired index is a storage member with no live entity.
            // The per-entity loop would skip it; the batch must not tag it, or the next entity
            // to recycle that index inherits the tag (review #4).
            var em = NewManager();
            var alive = em.CreateEntity();
            var dead = em.CreateEntity();
            em.AddComponent(alive, new Pos { X = 1 });
            em.DestroyEntity(dead);
            Assert.IsTrue(em.Store.RestoreComponentBoxed(dead.Index, typeof(Pos), new Pos { X = 2 }, out var error), error);

            em.AddComponentToAllWith<Pos, Tag>();

            Assert.AreEqual(1, em.Store.TryGetStorage<Tag>().Count);
            Assert.IsTrue(em.HasComponent<Tag>(alive));
            var recycled = em.CreateEntity();
            Assert.AreEqual(dead.Index, recycled.Index, "fixture: the dead index is recycled");
            Assert.IsFalse(em.HasComponent<Tag>(recycled), "the recycled entity inherited a tag");
        }

#if ENABLE_UNITY_COLLECTIONS_CHECKS
        // Only where the checks exist: without them the corrupt index is a real out-of-bounds write.
        // ── Unchecked pointer writes stay checked in checked builds (review #3) ────────

        [Test]
        public void Clear_WithACorruptDenseIndex_ThrowsInCheckedBuilds()
        {
            var em = NewManager();
            var e = em.CreateEntity();
            em.AddComponent(e, new Pos());
            var slice = em.Store.TryGetStorage<Pos>().GetSparseSet().GetEntitySlice();
            int saved = slice[0];
            slice[0] = 1 << 30;
            try { Assert.Throws<IndexOutOfRangeException>(() => em.Store.TryGetStorage<Pos>().Clear()); }
            finally { slice[0] = saved; }
        }

        [Test]
        public void RemoveComponents_WithACorruptDenseIndex_ThrowsInCheckedBuilds()
        {
            var em = NewManager();
            var a = em.CreateEntity(); var b = em.CreateEntity();
            em.AddComponent(a, new Pos()); em.AddComponent(b, new Pos());
            var slice = em.Store.TryGetStorage<Pos>().GetSparseSet().GetEntitySlice();
            int saved = slice[1];
            slice[1] = 1 << 30;   // the swap-and-pop reads the last member to move it into a's slot
            try { Assert.Throws<IndexOutOfRangeException>(() => em.RemoveComponents<Pos>(Native(new[] { a }))); }
            finally { slice[1] = saved; }
        }
#endif

        // ── Remove ──────────────────────────────────────────────────────────────────────

        [Test]
        public void RemoveComponentFromAll_SkipsAMemberWhoseEntityIsDead_AsTheLoopDoes()
        {
            // Review round 2, B3: the per-entity loop removes from live entities only; a component
            // restored onto a retired index stays, and the entity that recycles it inherits it.
            var loop = NewManager();
            var batch = NewManager();
            foreach (var em in new[] { loop, batch })
            {
                var alive = em.CreateEntity();
                var dead = em.CreateEntity();
                em.AddComponent(alive, new Pos { X = 1 });
                em.DestroyEntity(dead);
                Assert.IsTrue(em.Store.RestoreComponentBoxed(dead.Index, typeof(Pos), new Pos { X = 2 }, out var error), error);
            }
            var live = new List<int>(); loop.GetAllEntities(live);   // live ones only
            foreach (var index in live) loop.RemoveComponent<Pos>(loop.GetEntity(index));

            batch.RemoveComponentFromAll<Pos>();

            CollectionAssert.AreEqual(Dense<Pos>(loop), Dense<Pos>(batch), "the dead member stays, as in the loop");
            Assert.AreEqual(1, batch.Store.TryGetStorage<Pos>().Count);
            var recycled = batch.CreateEntity();
            Assert.AreEqual(loop.CreateEntity().Index, recycled.Index);
            Assert.IsTrue(batch.HasComponent<Pos>(recycled), "the per-entity loop leaves the restored component in place");
        }

        [Test]
        public void RemoveComponentFromAll_EmptiesTheStorage_AndLeavesTheEntitiesAlive()
        {
            var em = NewManager();
            var es = new Entity[30];
            for (int i = 0; i < es.Length; i++) { es[i] = em.CreateEntity(); em.AddComponent<Tag>(es[i]); em.AddComponent(es[i], new Pos { X = i }); }

            em.RemoveComponentFromAll<Tag>();

            Assert.AreEqual(0, em.Store.TryGetStorage<Tag>().Count);
            Assert.AreEqual(30, em.EntityCount);
            Assert.AreEqual(29, em.GetComponent<Pos>(es[29]).X);
            Assert.DoesNotThrow(() => em.RemoveComponentFromAll<Vel>(), "a type that has no storage is a no-op");
        }

        [Test]
        public void RemoveComponents_OfAComponentNoBatchMemberHas_DoesNotWaitForItsJobs()
        {
            var em = NewManager();
            var mover = em.CreateEntity(); em.AddComponent(mover, new Pos());
            var other = em.CreateEntity(); em.AddComponent<Tag>(other);
            var pos = em.Store.GetOrCreateStorage<Pos>();
            pos.AddDependency(new NoopJob().Schedule());

            em.RemoveComponents<Pos>(Native(new[] { other }));
            Assert.IsTrue(pos.HasPendingJobs, "nothing left Pos, so Pos's jobs keep running (M02-05)");

            em.RemoveComponents<Pos>(Native(new[] { mover }));
            Assert.IsFalse(pos.HasPendingJobs, "a structural change waits for the storage's jobs");
            pos.CompletePendingJobs();
        }

        // ── Destroy ─────────────────────────────────────────────────────────────────────

        [Test]
        public void DestroyEntities_DoesNotWaitForJobsOfStoragesTheBatchIsNotIn()
        {
            var em = NewManager();
            var mover = em.CreateEntity(); em.AddComponent(mover, new Pos());
            var a = em.CreateEntity(); em.AddComponent<Tag>(a);
            var b = em.CreateEntity(); em.AddComponent<Tag>(b);
            var pos = em.Store.GetOrCreateStorage<Pos>();
            pos.AddDependency(new NoopJob().Schedule());

            em.DestroyEntities(Native(new[] { a, b }));

            Assert.IsTrue(pos.HasPendingJobs);
            Assert.AreEqual(1, em.EntityCount);
            pos.CompletePendingJobs();
        }

        [Test]
        public void DestroyEntities_WithAReactiveWrapper_NotifiesEveryRemovedComponent()
        {
            var em = NewManager();
            var rem = new ReactiveEntityManager(em); _owned.Add(rem);
            var removed = new List<int>();
            rem.OnRemove<Pos>((index, c) => removed.Add(c.X));
            var es = new Entity[10];
            for (int i = 0; i < es.Length; i++) { es[i] = rem.CreateEntity(); rem.AddReactiveComponent(es[i], new Pos { X = i }); em.AddComponent<Tag>(es[i]); }

            em.DestroyEntities(Native(es));

            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 }, removed, "one OnRemove per entity, in batch order");
            Assert.AreEqual(0, em.EntityCount);
            Assert.AreEqual(0, rem.GetReactiveStorage<Pos>().Count);
            Assert.AreEqual(0, em.Store.TryGetStorage<Tag>().Count);
        }

        [Test]
        public void DestroyAllWith_DestroysExactlyTheEntitiesHoldingIt()
        {
            var em = NewManager();
            var keep = new List<Entity>(); var gone = new List<Entity>();
            for (int i = 0; i < 40; i++)
            {
                var e = em.CreateEntity();
                em.AddComponent(e, new Pos { X = i });
                if (i % 4 == 0) { em.AddComponent<Tag>(e); gone.Add(e); } else keep.Add(e);
            }

            em.DestroyAllWith<Tag>();

            foreach (var e in gone) Assert.IsFalse(em.Exists(e));
            foreach (var e in keep) { Assert.IsTrue(em.Exists(e)); Assert.AreEqual(e.Index - 1, em.GetComponent<Pos>(e).X); }
            Assert.AreEqual(keep.Count, em.EntityCount);
            Assert.AreEqual(keep.Count, em.Store.TryGetStorage<Pos>().Count);
        }

        [Test]
        public void DestroyAllWith_WithAReactiveWrapper_NotifiesEveryRemovedComponent()
        {
            var em = NewManager();
            var rem = new ReactiveEntityManager(em); _owned.Add(rem);
            var removed = new List<int>();
            rem.OnRemove<Pos>((index, c) => removed.Add(c.X));
            var kept = rem.CreateEntity();
            rem.AddReactiveComponent(kept, new Pos { X = -1 });
            for (int i = 0; i < 6; i++) { var e = rem.CreateEntity(); rem.AddReactiveComponent(e, new Pos { X = i }); em.AddComponent<Tag>(e); }

            em.DestroyAllWith<Tag>();

            removed.Sort();
            CollectionAssert.AreEqual(new[] { 0, 1, 2, 3, 4, 5 }, removed, "one OnRemove per destroyed entity");
            Assert.AreEqual(1, em.EntityCount);
            Assert.IsTrue(em.Exists(kept));
            Assert.AreEqual(1, rem.GetReactiveStorage<Pos>().Count);
            Assert.AreEqual(0, em.Store.TryGetStorage<Tag>().Count);
        }

        /// <summary>A storage whose job completion fails while armed, as a storage's would if Complete threw.</summary>
        private sealed class FailingStorage : IComponentStorage
        {
            public readonly HashSet<int> Members = new HashSet<int>();
            public bool Armed = true;
            public bool Contains(int entityIndex) => Members.Contains(entityIndex);
            public bool Remove(int entityIndex) { if (!Members.Contains(entityIndex)) return false; CompletePendingJobs(); return Members.Remove(entityIndex); }
            public void Clear() => Members.Clear();
            public int Count => Members.Count;
            public IReadOnlyList<int> GetEntityIndices() => new List<int>(Members);
            public long AllocatedBytes => 0;
            public void CompletePendingJobs() { if (Armed) throw new InvalidOperationException("injected job completion failure"); }
            public void Dispose() { }
        }

        private struct Failing : IComponent { }

        private static FailingStorage InjectFailingStorage(EntityManager em, params Entity[] members)
        {
            var field = typeof(ComponentStore).GetField("_storages", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(field, "ComponentStore._storages not found");
            var storages = (Dictionary<Type, IComponentStorage>)field.GetValue(em.Store);
            var failing = new FailingStorage();
            foreach (var e in members) failing.Members.Add(e.Index);
            storages[typeof(Failing)] = failing;
            return failing;
        }

        [Test]
        public void DestroyEntities_WhenJobCompletionFails_LeavesEveryEntityAlive()
        {
            // Review #2: jobs are completed before any bookkeeping changes, so a failing completion
            // leaves the batch's entities exactly as they were, count and components included.
            var em = NewManager();
            var a = em.CreateEntity(); var b = em.CreateEntity();
            em.AddComponent(a, new Pos { X = 1 }); em.AddComponent(b, new Pos { X = 2 });
            var failing = InjectFailingStorage(em, a, b);
            try
            {
                Assert.Throws<InvalidOperationException>(() => em.DestroyEntities(Native(new[] { a, b })));

                Assert.AreEqual(2, em.EntityCount);
                Assert.IsTrue(em.Exists(a) && em.Exists(b), "an entity was marked dead but still counted");
                Assert.AreEqual(1, em.GetComponent<Pos>(a).X);
                Assert.AreEqual(2, em.GetComponent<Pos>(b).X);
            }
            finally { failing.Armed = false; }
        }

        [Test]
        public void DestroyAllWith_WhenJobCompletionFails_LeavesEveryEntityAlive()
        {
            var em = NewManager();
            var a = em.CreateEntity(); var b = em.CreateEntity();
            em.AddComponent(a, new Pos { X = 1 }); em.AddComponent(b, new Pos { X = 2 });
            var failing = InjectFailingStorage(em, a, b);
            try
            {
                Assert.Throws<InvalidOperationException>(() => em.DestroyAllWith<Pos>());

                Assert.AreEqual(2, em.EntityCount);
                Assert.IsTrue(em.Exists(a) && em.Exists(b));
                Assert.AreEqual(2, em.Store.TryGetStorage<Pos>().Count);
            }
            finally { failing.Armed = false; }
        }

        [Test]
        public void DestroyAllWith_WithAReactiveWrapper_KeepsItsHandleBuffer()
        {
            // Review #5: the handle snapshot a reactive DestroyAllWith takes is a buffer kept by
            // the manager (one per callback nesting depth), not a fresh allocation per call.
            var em = NewManager();
            var rem = new ReactiveEntityManager(em); _owned.Add(rem);
            int removed = 0;
            rem.OnRemove<Pos>((index, c) => removed++);
            void Cycle()
            {
                for (int i = 0; i < 32; i++) { var e = rem.CreateEntity(); rem.AddReactiveComponent(e, new Pos { X = i }); em.AddComponent<Tag>(e); }
                em.DestroyAllWith<Tag>();
            }
            // Counted where the buffers are made (review round 2, B6): retained bytes alone cannot
            // tell a kept buffer from one freed and made again on every call.
            var made = typeof(EntityManager).GetField("_handleBuffersMade", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(made, "EntityManager._handleBuffersMade not found");
            Cycle();
            Assert.AreEqual(1, (int)made.GetValue(em), "one buffer for the one callback depth");
            for (int i = 0; i < 5; i++) Cycle();

            Assert.AreEqual(1, (int)made.GetValue(em), "a warmed call made a new handle buffer");
            Assert.AreEqual(32 * 6, removed);
            Assert.AreEqual(0, em.EntityCount);
        }

        [Test]
        public void DestroyEntities_KeepsTheArchetypeManagersViewInStep()
        {
            // ArchetypeManager learns about destroys through a counter that must advance by one
            // per destroyed entity, as the per-entity loop advances it.
            var em = NewManager();
            var archetypes = new ArchetypeManager(em); _owned.Add(archetypes);
            var created = archetypes.CreateEntities<PosDescriptor>(20);
            var subset = new Entity[10];
            Array.Copy(created, subset, 10);
            // The counter is internal (no InternalsVisibleTo for tests); read it as the
            // ArchetypeManager does, by its exact value.
            var counter = typeof(EntityManager).GetProperty("DestroyVersion", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Assert.IsNotNull(counter, "EntityManager.DestroyVersion not found");
            int before = (int)counter.GetValue(em);

            em.DestroyEntities(Native(subset));

            Assert.AreEqual(before + 10, (int)counter.GetValue(em), "one step per destroyed entity, as the per-entity loop takes");
            Assert.AreEqual(10, archetypes.GetEntityCount<PosDescriptor>());

            // A dead or repeated handle destroys nothing and must not count.
            em.DestroyEntities(Native(new[] { subset[0], subset[0], Entity.Null }));
            Assert.AreEqual(before + 10, (int)counter.GetValue(em));
        }

        private sealed class PosDescriptor : EntityDescriptor
        {
            protected override void Define() => Add<Pos>();
        }
    }
}
