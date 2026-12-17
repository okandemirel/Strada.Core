using NUnit.Framework;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Patterns;
using Strada.Core.Sync;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// Ownership and identity across the sync layer:
    ///   RT-02 ViewPool.Dispose left active views bound and registered.
    ///   RT-05 disposing one branch of a shared reactive chain froze the other.
    ///   RT-06 handles never reported a destroyed entity in the bootstrapped setup, and a
    ///         Clear let an old handle collide with a new registration.
    ///   RT-08 a double Release handed one mediator to two callers.
    ///   RT-03 the ECS view-sync system followed a different policy than the runner.
    /// </summary>
    [TestFixture]
    public class OwnershipAndIdentityTests
    {
        // --- RT-05 ------------------------------------------------------------------------------

        [Test]
        public void DisposingOneBranch_LeavesTheSharedOperatorAndTheOtherBranchAlive()
        {
            var source = new ReactiveProperty<int>(1);
            var shared = source.Select(x => x * 2);
            var left = shared.Where(x => x > 0);
            var right = shared.Select(x => x + 1);

            left.Dispose();
            source.Value = 5;

            Assert.That(shared.Value, Is.EqualTo(10), "the shared intermediate must keep following the source");
            Assert.That(right.Value, Is.EqualTo(11), "the surviving branch must keep updating");

            right.Dispose();
            Assert.That(source.SubscriberCount, Is.EqualTo(0), "with no branch left the intermediate lets go of the source");
        }

        [Test]
        public void ScopeOwnedOperators_DisposeWithTheScope_WithoutFreezingAnotherScope()
        {
            var source = new ReactiveProperty<int>(1);
            var shared = source.Select(x => x * 2);
            var screenA = new BindingScope();
            var screenB = new BindingScope();
            var a = screenA.Where(shared, x => x > 0);
            var b = screenB.Select(shared, x => x + 1);

            screenA.Dispose();
            source.Value = 3;

            Assert.That(b.Value, Is.EqualTo(7));
            screenB.Dispose();
            shared.Dispose();
            Assert.That(source.SubscriberCount, Is.EqualTo(0));
        }

        // --- RT-06 ------------------------------------------------------------------------------

        [Test]
        public void HandleRegistry_WithAttachedManager_ReportsADestroyedEntityInvalid()
        {
            using var em = new EntityManager();
            var registry = new EntityHandleRegistry();        // the bootstrapper's way
            registry.AttachManager(em);
            var e = em.CreateEntity();
            var handle = registry.Register(e);
            Assert.That(registry.IsValid(handle), Is.True);

            em.DestroyEntity(e);

            Assert.That(registry.IsValid(handle), Is.False);
            Assert.That(registry.Resolve(handle), Is.EqualTo(Entity.Null));
        }

        [Test]
        public void HandleRegistry_AfterClear_AnOldHandleCannotReachANewRegistration()
        {
            using var em = new EntityManager();
            var registry = new EntityHandleRegistry(em);
            var old = registry.Register(em.CreateEntity());    // id 1, version 1

            registry.Clear();
            var fresh = em.CreateEntity();                     // a new entity
            var current = registry.Register(fresh);            // must not be id 1 again

            Assert.That(current.Id, Is.Not.EqualTo(old.Id));
            Assert.That(registry.Resolve(old), Is.EqualTo(Entity.Null));
            registry.Unregister(old);
            Assert.That(registry.IsValid(current), Is.True, "unregistering a stale handle must not remove the new one");
        }

        [Test]
        public void ECSBuilder_GivesTheRegistryItsEntityManager()
        {
            using var world = new Strada.Core.ECS.World.ECSBuilder().Build();
            // The registry is injected into SystemBase systems; reach it through one.
            var probe = new RegistryProbe();
            using var probed = new Strada.Core.ECS.World.ECSBuilder().WithSystem(_ => probe).Build();

            Assert.That(probe.Registry, Is.Not.Null);
            Assert.That(probe.Registry.ChecksLiveness, Is.True);
        }

        private sealed class RegistryProbe : Strada.Core.ECS.Systems.SystemBase
        {
            public EntityHandleRegistry Registry => HandleRegistry;
            protected override void OnUpdate(float deltaTime) { }
        }

        // --- RT-08 ------------------------------------------------------------------------------

        public sealed class ProbeView : View { }

        public sealed class ProbeMediator : EntityMediator<ProbeView>
        {
            protected override void OnBind() { }
            protected override void OnUnbind() { }
        }

        [Test]
        public void MediatorRegistry_DoubleRelease_DoesNotHandOneMediatorToTwoCallers()
        {
            using var container = new ContainerBuilder().Build();
            using var em = new EntityManager();
            var go = new GameObject("view");
            try
            {
                var view = go.AddComponent<ProbeView>();
                var registry = new MediatorRegistry(container);
                var first = registry.Create<ProbeMediator, ProbeView>(em.CreateEntity(), view);
                registry.Release<ProbeMediator, ProbeView>(first);
                registry.Release<ProbeMediator, ProbeView>(first);   // must be a no-op

                var a = registry.Create<ProbeMediator, ProbeView>(em.CreateEntity(), view);
                var b = registry.Create<ProbeMediator, ProbeView>(em.CreateEntity(), view);

                Assert.That(a, Is.Not.SameAs(b), "RT-08: the pool must not hold the same instance twice");
                Assert.That(registry.ActiveCount, Is.EqualTo(2));
                registry.Dispose();
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }

        // --- RT-03 ------------------------------------------------------------------------------

        [Test]
        public void ViewSyncSystem_DefaultsToForceAll_LikeTheRunner()
        {
            Assert.That(new ViewSyncSystem().Mode, Is.EqualTo(ViewSyncMode.ForceAll));
        }

        // --- RT-02 ------------------------------------------------------------------------------

        public sealed class OwnedView : EntityView
        {
            protected override void OnBind() { }
        }

        [Test]
        public void ViewPoolDispose_ReleasesActiveViews()
        {
            using var em = new EntityManager();
            using var container = new ContainerBuilder().Build();
            var registry = new ViewRegistry(em, container);
            var prefab = new GameObject("prefab");
            prefab.AddComponent<OwnedView>();
            try
            {
                var pool = new ViewPool<OwnedView>(prefab, container, em, registry);
                var entity = em.CreateEntity();
                var view = pool.Spawn(entity);
                Assert.That(registry.HasView(entity), Is.True);

                pool.Dispose();

                Assert.That(pool.ActiveCount, Is.EqualTo(0), "RT-02: Dispose must despawn the active views");
                Assert.That(registry.HasView(entity), Is.False, "and unregister them");
                Assert.That(view.IsBound, Is.False, "and unbind them");
            }
            finally
            {
                registry.Dispose();
                Object.DestroyImmediate(prefab);
            }
        }
    }
}
