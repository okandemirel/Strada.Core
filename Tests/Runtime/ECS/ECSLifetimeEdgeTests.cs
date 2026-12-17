using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Archetypes;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Reactive;
using Strada.Core.ECS.Systems;
using Strada.Core.ECS.World;

namespace Strada.Core.Tests.Tests.Runtime.ECS
{
    /// <summary>
    /// M02-51: a typed system's callback read deltaTime from a field, which a re-entrant
    ///   Update of the same system overwrote for the rest of the outer pass.
    /// M02-54: RestoreState read the caller's arrays again after Clear(), whose reactive OnRemove
    ///   callbacks run user code, so it could apply a snapshot other than the one it validated.
    /// M02-56: a disposed ArchetypeManager kept creating and tracking entities, and a disposed
    ///   ReactiveEntityManager kept creating storages nothing would ever clean.
    /// M02-59: ECSBuilder.WithSystem(null) failed only at Build, as a NullReferenceException.
    /// </summary>
    [TestFixture]
    public sealed class ECSLifetimeEdgeTests
    {
        private struct Tick : IComponent { public int Value; }

        private sealed class ReentrantSystem : SystemBase<Tick>
        {
            public readonly List<float> Seen = new List<float>();
            private bool _reentered;

            protected override void OnUpdateEntity(int entityIndex, ref Tick c1, float deltaTime)
            {
                Seen.Add(deltaTime);
                if (_reentered) return;
                _reentered = true;
                Update(0.5f);
            }
        }

        private sealed class Descriptor : IEntityDescriptor
        {
            public Type[] ComponentTypes => new[] { typeof(Tick) };
            public void InitializeComponents(EntityManager manager, Entity entity) => manager.AddComponent(entity, new Tick());
        }

        private sealed class NoopSystem : ISystem
        {
            public void Initialize() { }
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        [Test]
        public void AReentrantUpdate_DoesNotChangeTheDeltaTimeOfTheOuterPass()
        {
            using var em = new EntityManager();
            em.AddComponent(em.CreateEntity(), new Tick());
            em.AddComponent(em.CreateEntity(), new Tick());
            var system = new ReentrantSystem();
            system.Inject(em);
            system.Initialize();

            system.Update(1f);

            // Outer entity 1, then the nested pass over both entities, then outer entity 2.
            Assert.That(system.Seen, Is.EqualTo(new[] { 1f, 0.5f, 0.5f, 1f }));
            system.Dispose();
        }

        [Test]
        public void RestoreState_AppliesTheSnapshotItValidated_WhenAClearCallbackChangesTheCallersArrays()
        {
            using var em = new EntityManager();
            var entity = em.CreateEntity();
            em.CaptureState(out var next, out var active, out var versions);
            var reactive = new ReactiveEntityManager(em);
            try
            {
                reactive.AddReactiveComponent(entity, new Tick());
                reactive.OnRemove<Tick>((index, value) =>
                {
                    versions[entity.Index] = 0;
                    Array.Clear(active, 0, active.Length);
                });

                em.RestoreState(next, active, versions);

                Assert.That(em.Exists(entity), Is.True, "the validated snapshot, not the arrays as the callback left them");
            }
            finally
            {
                reactive.Dispose();
            }
        }

        [Test]
        public void ADisposedArchetypeManager_RefusesToCreateEntities()
        {
            using var em = new EntityManager();
            var archetypes = new ArchetypeManager(em);
            archetypes.Dispose();

            Assert.Throws<ObjectDisposedException>(() => archetypes.CreateEntity<Descriptor>());
            Assert.Throws<ObjectDisposedException>(() => archetypes.CreateEntities<Descriptor>(2));
            Assert.Throws<ObjectDisposedException>(() => archetypes.CreateEntities<Descriptor>(new Entity[2].AsSpan()));
            Assert.That(em.EntityCount, Is.EqualTo(0), "no entity was created behind the refusal");
        }

        [Test]
        public void ADisposedReactiveEntityManager_RefusesNewStorages_AndDisposesOnce()
        {
            using var em = new EntityManager();
            var reactive = new ReactiveEntityManager(em);
            reactive.Dispose();

            Assert.Throws<ObjectDisposedException>(() => reactive.GetReactiveStorage<Tick>());
            Assert.DoesNotThrow(() => reactive.Dispose());
        }

        [Test]
        public void WithSystem_ANullFactory_IsRefusedAtTheCall()
        {
            var builder = new ECSBuilder();
            Assert.Throws<ArgumentNullException>(() => builder.WithSystem<NoopSystem>((Func<Strada.Core.ECS.World.World, NoopSystem>)null));
        }
    }
}
