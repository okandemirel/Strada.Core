using System;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.ECS;
using Strada.Core.ECS.Archetypes;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.World;

namespace Strada.Core.Tests.Tests.Runtime.ECS
{
    /// <summary>
    /// Ownership on failure paths.
    ///   ECS-06: a system factory that throws during ECSBuilder.Build leaked the World.
    ///   ECS-07: a descriptor that throws left a half-initialized entity alive and untracked.
    ///   ECS-08: a system added to an earlier phase during Initialize was never initialized.
    /// </summary>
    [TestFixture]
    public class ECSOwnershipTests
    {
        struct Health : IComponent { public int Value; }

        // --- ECS-06 -----------------------------------------------------------------------------

        private sealed class DisposeTrackingSystem : ISystem
        {
            public static int Disposed;
            public void Initialize() { }
            public void Update(float deltaTime) { }
            public void Dispose() => Disposed++;
        }

        private sealed class NeverBuilt : ISystem
        {
            public void Initialize() { }
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        [Test]
        public void Build_WhenAFactoryThrows_ReleasesEverythingBuiltSoFar()
        {
            DisposeTrackingSystem.Disposed = 0;
            var builder = new ECSBuilder()
                .WithSystem(_ => new DisposeTrackingSystem())
                .WithSystem<NeverBuilt>(_ => throw new InvalidOperationException("factory failed"));

            Assert.Throws<InvalidOperationException>(() => builder.Build());

            Assert.That(DisposeTrackingSystem.Disposed, Is.EqualTo(1), "ECS-06: the system built before the failure must be released");
        }

        [Test]
        public void Build_WhenAFactoryReturnsNull_Throws_AndReleases()
        {
            DisposeTrackingSystem.Disposed = 0;
            var builder = new ECSBuilder()
                .WithSystem(_ => new DisposeTrackingSystem())
                .WithSystem<NeverBuilt>(_ => null);

            Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.That(DisposeTrackingSystem.Disposed, Is.EqualTo(1));
        }

        // --- ECS-07 -----------------------------------------------------------------------------

        private sealed class FlakyDescriptor : IEntityDescriptor
        {
            public static int FailOnCall = int.MaxValue;
            public static int Calls;
            public Type[] ComponentTypes => new[] { typeof(Health) };
            public void InitializeComponents(EntityManager manager, Entity entity)
            {
                Calls++;
                manager.AddComponent(entity, new Health { Value = 1 });
                if (Calls == FailOnCall) throw new InvalidOperationException("descriptor failed");
            }
        }

        [Test]
        public void CreateEntity_WhenTheDescriptorThrows_LeavesNoEntityBehind()
        {
            using var em = new EntityManager();
            using var archetypes = new ArchetypeManager(em);
            FlakyDescriptor.Calls = 0;
            FlakyDescriptor.FailOnCall = 1;

            Assert.Throws<InvalidOperationException>(() => archetypes.CreateEntity<FlakyDescriptor>());

            Assert.That(em.EntityCount, Is.EqualTo(0), "ECS-07: the half-built entity must be destroyed");
            Assert.That(archetypes.GetEntities<FlakyDescriptor>(), Is.Empty);
        }

        [Test]
        public void CreateEntities_WhenTheDescriptorThrowsMidBatch_RollsTheBatchBack()
        {
            using var em = new EntityManager();
            using var archetypes = new ArchetypeManager(em);
            FlakyDescriptor.Calls = 0;
            FlakyDescriptor.FailOnCall = 3;

            Assert.Throws<InvalidOperationException>(() => archetypes.CreateEntities<FlakyDescriptor>(5));

            Assert.That(em.EntityCount, Is.EqualTo(0), "the entities created before the failure are rolled back too");
            Assert.That(archetypes.GetEntities<FlakyDescriptor>(), Is.Empty);
        }

        // --- ECS-08 -----------------------------------------------------------------------------

        private sealed class Countable : ISystem
        {
            public int Initialized;
            public void Initialize() => Initialized++;
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        private sealed class AddsAnotherSystemOnInit : ISystem
        {
            public SystemScheduler Scheduler;
            public Countable Added = new Countable();
            public void Initialize() => Scheduler.AddSystem(Added, UpdatePhase.Initialization);
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        [Test]
        public void SystemAddedToAnEarlierPhaseDuringInitialize_IsInitializedOnce()
        {
            var scheduler = new SystemScheduler();
            var adder = new AddsAnotherSystemOnInit { Scheduler = scheduler };
            scheduler.AddSystem(adder, UpdatePhase.Update);   // Update runs after Initialization

            scheduler.Initialize();

            Assert.That(adder.Added.Initialized, Is.EqualTo(1), "ECS-08: a system added into a phase already passed must still be initialized, once");
            scheduler.Dispose();
        }

        // --- M02-04: a World does not dispose a bus it was handed ------------------------------

        private struct Ping { }

        [Test]
        public void WorldDispose_LeavesABusPassedThroughWithEventBus_Alive()
        {
            using var bus = new EventBus();
            int received = 0;
            bus.Subscribe<Ping>(_ => received++);

            var world = new ECSBuilder().WithEventBus(bus).Build();
            world.Dispose();

            Assert.DoesNotThrow(() => bus.Publish(new Ping()), "M02-04: the caller owns the bus it passed in");
            Assert.That(received, Is.EqualTo(1), "its subscriptions must survive the World");
        }

        [Test]
        public void FailedBuild_LeavesABusPassedThroughWithEventBus_Alive()
        {
            using var bus = new EventBus();
            var builder = new ECSBuilder()
                .WithEventBus(bus)
                .WithSystem<NeverBuilt>(_ => throw new InvalidOperationException("factory failed"));

            Assert.Throws<InvalidOperationException>(() => builder.Build());

            Assert.DoesNotThrow(() => bus.Publish(new Ping()));
        }
    }
}
