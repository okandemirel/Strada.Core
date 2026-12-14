using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Jobs;
using Strada.Core.ECS.Storage;
using Unity.Collections;

namespace Strada.Core.Tests.Tests.Runtime.ECS.Storage
{
    /// <summary>
    /// M02-01: SparseSet.AddRange appended entities without bumping the structural version,
    /// so a storage pair memoised as aligned stayed "aligned" and the aligned parallel job
    /// paired one entity's T1 with another entity's T2.
    /// </summary>
    [TestFixture]
    public class AddRangeAlignmentTests
    {
        public struct Owned : IComponent
        {
            public int Owner;
            public int PairedWith;
        }

        public struct Partner : IComponent
        {
            public int Owner;
        }

        public struct PairJob : IJobComponent<Owned, Partner>
        {
            public void Execute(int entity, ref Owned owned, ref Partner partner) => owned.PairedWith = partner.Owner;
        }

        [Test]
        public void AddRange_WithinCapacity_ChangesTheStructuralVersion()
        {
            // Pre-sized so neither capacity check grows the set: growth bumps the version on
            // its own and would hide the missing bump.
            var set = new SparseSet<Partner>(64, 64, Allocator.Temp);
            var ids = new NativeArray<int>(new[] { 2, 3 }, Allocator.Temp);
            var data = new NativeArray<Partner>(new[] { new Partner { Owner = 2 }, new Partner { Owner = 3 } }, Allocator.Temp);
            try
            {
                set.Add(1, new Partner { Owner = 1 });
                int before = set.StructuralVersion;

                set.AddRange(ids, data);

                Assert.That(set.Count, Is.EqualTo(3));
                Assert.That(set.StructuralVersion, Is.Not.EqualTo(before),
                    "appending entities is a structural change");
            }
            finally
            {
                ids.Dispose();
                data.Dispose();
                set.Dispose();
            }
        }

        [Test]
        public void AlignedJob_AfterAddRangeInDifferentOrders_PairsEachEntityWithItsOwnComponents()
        {
            var manager = new EntityManager(64);
            var ids = new NativeArray<int>(2, Allocator.Temp);
            var owned = new NativeArray<Owned>(2, Allocator.Temp);
            var partners = new NativeArray<Partner>(2, Allocator.Temp);
            try
            {
                var e1 = manager.CreateEntity();
                var e2 = manager.CreateEntity();
                var e3 = manager.CreateEntity();
                manager.AddComponent(e1, new Owned { Owner = e1.Index });
                manager.AddComponent(e1, new Partner { Owner = e1.Index });

                var ownedStorage = manager.Store.GetOrCreateStorage<Owned>();
                var partnerStorage = manager.Store.GetOrCreateStorage<Partner>();

                // Primes the alignment memo: both storages hold [e1].
                EntityJobs.Schedule(new PairJob(), ownedStorage, partnerStorage).Complete();

                ids[0] = e2.Index; ids[1] = e3.Index;
                owned[0] = new Owned { Owner = e2.Index }; owned[1] = new Owned { Owner = e3.Index };
                ref var ownedSet = ref ownedStorage.GetSparseSet();
                ownedSet.AddRange(ids, owned);

                ids[0] = e3.Index; ids[1] = e2.Index;
                partners[0] = new Partner { Owner = e3.Index }; partners[1] = new Partner { Owner = e2.Index };
                ref var partnerSet = ref partnerStorage.GetSparseSet();
                partnerSet.AddRange(ids, partners);

                EntityJobs.Schedule(new PairJob(), ownedStorage, partnerStorage).Complete();

                foreach (var e in new[] { e1, e2, e3 })
                    Assert.That(manager.GetComponent<Owned>(e).PairedWith, Is.EqualTo(e.Index),
                        $"entity {e.Index} was paired with another entity's Partner");
            }
            finally
            {
                ids.Dispose();
                owned.Dispose();
                partners.Dispose();
                manager.Dispose();
            }
        }
    }
}
