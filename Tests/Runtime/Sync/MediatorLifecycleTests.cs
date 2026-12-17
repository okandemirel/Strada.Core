using System;
using System.Collections;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Patterns;
using Strada.Core.Sync;
using UnityEngine;
using UnityEngine.TestTools;
using Strada.Core.Tests.Tests.Runtime.Services;
using StradaPlayerLoop = Strada.Core.Core.PlayerLoop;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// M03-04: nothing ever ran a mediator's OnUpdate, and nothing drove MediatorRegistry at
    /// all, so the documented "auto-sync" was manual.
    /// M03-05: a throwing OnUnbind leaked every bus subscription of its mediator and aborted
    /// ReleaseAll, and an Unbind called from OnUnbind recursed without end.
    /// </summary>
    public class MediatorLifecycleTests
    {
        public struct Hp : IComponent { public int Value; }
        public struct Ping { }

        public sealed class LifecycleView : View { }

        public sealed class UpdatingMediator : EntityMediator<LifecycleView>
        {
            public int Updates;
            public int Synced;
            public Action<UpdatingMediator> OnUpdateHook;
            protected override void OnBind()
            {
                Updates = 0;
                Synced = 0;
                OnUpdateHook = null;
                AutoSync<Hp>(_ => Synced++);
            }
            protected override void OnUnbind() { }
            protected override void OnUpdate(float deltaTime)
            {
                Updates++;
                OnUpdateHook?.Invoke(this);
            }
        }

        public sealed class ThrowingUnbindMediator : EntityMediator<LifecycleView>
        {
            protected override void OnBind() => Subscribe<Ping>(_ => { });
            protected override void OnUnbind() => throw new InvalidOperationException("OnUnbind failed on purpose");
        }

        public sealed class SubscribingMediator : EntityMediator<LifecycleView>
        {
            protected override void OnBind() => Subscribe<Ping>(_ => { });
            protected override void OnUnbind() { }
        }

        // Its own type, so the static pool it is rented from holds nothing from other tests.
        public sealed class ThrowingUnbindTwiceMediator : EntityMediator<LifecycleView>
        {
            protected override void OnBind() { }
            protected override void OnUnbind() => throw new InvalidOperationException("OnUnbind failed on purpose");
        }

        // Releases itself from OnUnbind, through the registry that holds it.
        public sealed class SelfReleasingMediator : EntityMediator<LifecycleView>
        {
            public MediatorRegistry Registry;
            protected override void OnBind() { }
            protected override void OnUnbind() => Registry?.Release<SelfReleasingMediator, LifecycleView>(this);
        }

        // Releases itself from a binding callback, i.e. inside SyncBindings.
        public sealed class ReleasedInSyncMediator : EntityMediator<LifecycleView>
        {
            public MediatorRegistry Registry;
            public int Updates;
            protected override void OnBind()
            {
                Updates = 0;
                AutoSync<Hp>(_ => Registry?.Release<ReleasedInSyncMediator, LifecycleView>(this));
            }
            protected override void OnUnbind() { }
            protected override void OnUpdate(float deltaTime) => Updates++;
        }

        // Releases itself and creates its replacement from OnUpdate.
        public sealed class ReplacingMediator : EntityMediator<LifecycleView>
        {
            public static MediatorRegistry Registry;
            public static LifecycleView ViewForReplacement;
            public static int Updates;
            protected override void OnBind() { }
            protected override void OnUnbind() { }
            protected override void OnUpdate(float deltaTime)
            {
                Updates++;
                if (Updates >= 50) return;   // bounds the broken behaviour so the test ends
                var entity = Entity;
                Registry.Release<ReplacingMediator, LifecycleView>(this);
                Registry.Create<ReplacingMediator, LifecycleView>(entity, ViewForReplacement);
            }
        }

        // B2: A is visited first; B's binding callback changes A's component and calls SyncAll.
        public sealed class NestedSyncA : EntityMediator<LifecycleView>
        {
            public static int Calls;
            protected override void OnBind() => AutoSync<Hp>(_ => Calls++);
            protected override void OnUnbind() { }
        }

        public sealed class NestedSyncB : EntityMediator<LifecycleView>
        {
            public static int Calls;
            public static int UpdatesOfB;
            public static MediatorRegistry Registry;
            public static EntityManager Entities;
            public static Entity A;
            protected override void OnBind() => AutoSync<Hp>(_ =>
            {
                Calls++;
                Entities.SetComponent(A, new Hp { Value = 77 });
                Registry.SyncAll();
            });
            protected override void OnUnbind() { }
            protected override void OnUpdate(float deltaTime) => UpdatesOfB++;
        }

        // B3: the first binding releases the mediator and rents the same instance for another
        // entity at once; the second binding must not run for that replacement in the old pass.
        public sealed class ReRentingMediator : EntityMediator<LifecycleView>
        {
            public static MediatorRegistry Registry;
            public static EntityManager Entities;
            public static LifecycleView View;
            public static Entity Other;
            public static ReRentingMediator Replacement;
            public static bool Replaced;
            public static int SecondCallsForOther;
            protected override void OnBind()
            {
                AutoSync<Hp>(_ =>
                {
                    if (Replaced) return;
                    Replaced = true;
                    Registry.Release<ReRentingMediator, LifecycleView>(this);
                    Replacement = Registry.Create<ReRentingMediator, LifecycleView>(Other, View);
                    Entities.SetComponent(Other, new Hp { Value = 99 });
                });
                AutoSync<Hp>(_ => { if (Entity.Equals(Other)) SecondCallsForOther++; });
            }
            protected override void OnUnbind() { }
        }

        // B5: OnUnbind throws once; OnDispose is counted.
        public sealed class ThrowOnceMediator : EntityMediator<LifecycleView>
        {
            public static bool Throw;
            public static int Disposed;
            protected override void OnBind() { }
            protected override void OnUnbind()
            {
                if (!Throw) return;
                Throw = false;
                throw new InvalidOperationException("OnUnbind failed on purpose");
            }
            protected override void OnDispose() => Disposed++;
        }

        public sealed class ReentrantUnbindMediator : EntityMediator<LifecycleView>
        {
            public int UnbindCalls;
            protected override void OnBind()
            {
                UnbindCalls = 0;
                Subscribe<Ping>(_ => { });
            }
            protected override void OnUnbind()
            {
                UnbindCalls++;
                Unbind();
            }
        }

        private EntityManager _entities;
        private EventBus _bus;
        private IContainer _container;
        private GameObject _go;
        private LifecycleView _view;

        [SetUp]
        public void SetUp()
        {
            _entities = new EntityManager();
            _bus = new EventBus();
            var builder = new ContainerBuilder();
            builder.RegisterInstance(_entities);
            builder.RegisterInstance<IEventBus>(_bus);
            _container = builder.Build();
            _go = new GameObject("view");
            _view = _go.AddComponent<LifecycleView>();
        }

        [TearDown]
        public void TearDown()
        {
            _container?.Dispose();
            _bus?.Dispose();
            _entities?.Dispose();
            UnityEngine.Object.DestroyImmediate(_go);
        }

        private Entity EntityWithHp()
        {
            var e = _entities.CreateEntity();
            _entities.AddComponent(e, new Hp { Value = 1 });
            return e;
        }

        // --- M03-04 -------------------------------------------------------------------------

        [Test]
        public void UpdateAll_SyncsBindingsAndRunsOnUpdate()
        {
            var registry = new MediatorRegistry(_container);
            var e = EntityWithHp();
            var mediator = registry.Create<UpdatingMediator, LifecycleView>(e, _view);

            _entities.SetComponent(e, new Hp { Value = 2 });
            registry.UpdateAll(0.016f);

            Assert.That(mediator.Updates, Is.EqualTo(1));
            Assert.That(mediator.Synced, Is.GreaterThan(0));
            registry.Dispose();
        }

        [Test]
        public void UpdateAll_SurvivesAMediatorReleasingItselfAndAnother()
        {
            var registry = new MediatorRegistry(_container);
            var first = registry.Create<UpdatingMediator, LifecycleView>(EntityWithHp(), _view);
            var second = registry.Create<UpdatingMediator, LifecycleView>(EntityWithHp(), _view);
            var third = registry.Create<UpdatingMediator, LifecycleView>(EntityWithHp(), _view);
            second.OnUpdateHook = m =>
            {
                registry.Release<UpdatingMediator, LifecycleView>(first);
                registry.Release<UpdatingMediator, LifecycleView>(m);
            };

            registry.UpdateAll(0.016f);

            Assert.That(third.Updates, Is.EqualTo(1), "the mediator after the released ones was skipped or repeated");
            Assert.That(registry.ActiveCount, Is.EqualTo(1));
            registry.Dispose();
        }

        [Test]
        public void UpdateAll_DoesNotRunOnUpdate_ForAMediatorItsBindingsReleased()
        {
            var registry = new MediatorRegistry(_container);
            var e = EntityWithHp();
            var mediator = registry.Create<ReleasedInSyncMediator, LifecycleView>(e, _view);
            mediator.Registry = registry;
            _entities.SetComponent(e, new Hp { Value = 7 });

            registry.UpdateAll(0.016f);

            Assert.That(registry.ActiveCount, Is.EqualTo(0));
            Assert.That(mediator.Updates, Is.EqualTo(0), "OnUpdate ran on a released mediator");
            registry.Dispose();
        }

        [Test]
        public void NestedSyncAll_FromABindingCallback_StillDeliversToAMediatorVisitedEarlier()
        {
            var registry = new MediatorRegistry(_container);
            var a = EntityWithHp();
            var b = EntityWithHp();
            NestedSyncA.Calls = NestedSyncB.Calls = NestedSyncB.UpdatesOfB = 0;
            NestedSyncB.Registry = registry;
            NestedSyncB.Entities = _entities;
            NestedSyncB.A = a;
            try
            {
                registry.Create<NestedSyncA, LifecycleView>(a, _view);
                registry.Create<NestedSyncB, LifecycleView>(b, _view);
                _entities.SetComponent(b, new Hp { Value = 5 });

                registry.UpdateAll(0.016f);

                Assert.That(NestedSyncA.Calls, Is.EqualTo(1), "the nested SyncAll dropped A's change");
                Assert.That(NestedSyncB.Calls, Is.EqualTo(1));
                Assert.That(NestedSyncB.UpdatesOfB, Is.EqualTo(1), "a nested pass must not replay OnUpdate");
            }
            finally
            {
                NestedSyncB.Registry = null;
                registry.Dispose();
            }
        }

        [Test]
        public void SyncBindings_StopsWhenABindingReRentsTheMediator()
        {
            var registry = new MediatorRegistry(_container);
            var first = EntityWithHp();
            var other = EntityWithHp();
            ReRentingMediator.Registry = registry;
            ReRentingMediator.Entities = _entities;
            ReRentingMediator.View = _view;
            ReRentingMediator.Other = other;
            ReRentingMediator.Replaced = false;
            ReRentingMediator.SecondCallsForOther = 0;
            try
            {
                var original = registry.Create<ReRentingMediator, LifecycleView>(first, _view);
                _entities.SetComponent(first, new Hp { Value = 5 });

                registry.SyncAll();

                Assert.That(ReRentingMediator.Replacement, Is.SameAs(original), "the pool did not hand back the same instance; the test proves nothing");
                Assert.That(ReRentingMediator.SecondCallsForOther, Is.EqualTo(0), "the old pass synced the replacement's binding");

                registry.SyncAll();
                Assert.That(ReRentingMediator.SecondCallsForOther, Is.EqualTo(1), "the replacement's own pass delivers the change once");
            }
            finally
            {
                ReRentingMediator.Registry = null;
                registry.Dispose();
            }
        }

        [Test]
        public void Release_WhoseTeardownThrows_StillDisposesTheMediatorOnce()
        {
            var registry = new MediatorRegistry(_container);
            ThrowOnceMediator.Throw = true;
            ThrowOnceMediator.Disposed = 0;
            var mediator = registry.Create<ThrowOnceMediator, LifecycleView>(_entities.CreateEntity(), _view);

            Assert.Throws<InvalidOperationException>(() => registry.Release<ThrowOnceMediator, LifecycleView>(mediator));
            registry.Dispose();

            Assert.That(ThrowOnceMediator.Disposed, Is.EqualTo(1));
        }

        [Test]
        public void UpdateAll_IsBoundedByTheMembershipItStartedWith()
        {
            var registry = new MediatorRegistry(_container);
            ReplacingMediator.Registry = registry;
            ReplacingMediator.ViewForReplacement = _view;
            ReplacingMediator.Updates = 0;
            try
            {
                registry.Create<ReplacingMediator, LifecycleView>(_entities.CreateEntity(), _view);

                registry.UpdateAll(0.016f);

                Assert.That(ReplacingMediator.Updates, Is.EqualTo(1), "a replacement created during the pass ran in that same pass");
                Assert.That(registry.ActiveCount, Is.EqualTo(1));
            }
            finally
            {
                ReplacingMediator.Registry = null;
                registry.Dispose();
            }
        }

        [UnityTest]
        public IEnumerator AutoUpdateRegistry_IsDrivenByThePlayerLoop_UntilDisposed()
        {
            StradaPlayerLoop.Initialize();
            var registry = new MediatorRegistry(_container, autoUpdate: true);
            try
            {
                var mediator = registry.Create<UpdatingMediator, LifecycleView>(EntityWithHp(), _view);

                yield return null;
                yield return null;

                Assert.That(mediator.Updates, Is.GreaterThan(0), "nothing drove the registry");

                int registered = PlayerLoopProbe.UpdateCallbackCount();
                registry.Dispose();
                Assert.That(PlayerLoopProbe.UpdateCallbackCount(), Is.EqualTo(registered - 1),
                    "a disposed registry must unregister its PlayerLoop callback");
            }
            finally
            {
                registry.Dispose();
                StradaPlayerLoop.Shutdown();
            }
        }

        // --- M03-05 -------------------------------------------------------------------------

        [Test]
        public void ThrowingOnUnbind_ReachesTheCaller_AfterTheBusSubscriptionsAreReleased()
        {
            var registry = new MediatorRegistry(_container);
            var mediator = registry.Create<ThrowingUnbindMediator, LifecycleView>(_entities.CreateEntity(), _view);
            Assert.That(_bus.GetSubscriberCount<Ping>(), Is.EqualTo(1));

            var thrown = Assert.Throws<InvalidOperationException>(() => mediator.Unbind());

            Assert.That(thrown.Message, Does.Contain("OnUnbind failed on purpose"));
            Assert.That(_bus.GetSubscriberCount<Ping>(), Is.EqualTo(0), "the mediator's bus subscription leaked");
            Assert.That(mediator.IsBound, Is.False);
            registry.Dispose();
        }

        [Test]
        public void Release_OfAMediatorWhoseTeardownThrows_RethrowsAndNeverPoolsIt()
        {
            var registry = new MediatorRegistry(_container);
            var failed = registry.Create<ThrowingUnbindMediator, LifecycleView>(_entities.CreateEntity(), _view);

            Assert.Throws<InvalidOperationException>(() => registry.Release<ThrowingUnbindMediator, LifecycleView>(failed));
            Assert.That(registry.ActiveCount, Is.EqualTo(0));

            var next = registry.Create<ThrowingUnbindMediator, LifecycleView>(_entities.CreateEntity(), _view);
            Assert.That(next, Is.Not.SameAs(failed), "a mediator whose teardown failed went back to the pool");
            Assert.Throws<InvalidOperationException>(() => registry.Dispose());
        }

        [Test]
        public void Release_AfterADirectUnbindThrew_DoesNotPoolTheMediator()
        {
            var registry = new MediatorRegistry(_container);
            var failed = registry.Create<ThrowingUnbindTwiceMediator, LifecycleView>(_entities.CreateEntity(), _view);

            Assert.Throws<InvalidOperationException>(() => failed.Unbind());
            registry.Release<ThrowingUnbindTwiceMediator, LifecycleView>(failed);   // already unbound: nothing throws

            Assert.That(registry.ActiveCount, Is.EqualTo(0));
            var next = registry.Create<ThrowingUnbindTwiceMediator, LifecycleView>(_entities.CreateEntity(), _view);
            Assert.That(next, Is.Not.SameAs(failed), "a mediator whose teardown failed went back to the pool");
            Assert.Throws<InvalidOperationException>(() => registry.Dispose());
        }

        [Test]
        public void ReleaseAll_WithOneThrowingMediator_ReleasesTheOthers_ThenRethrows()
        {
            var registry = new MediatorRegistry(_container);
            registry.Create<SubscribingMediator, LifecycleView>(_entities.CreateEntity(), _view);
            registry.Create<ThrowingUnbindMediator, LifecycleView>(_entities.CreateEntity(), _view);
            registry.Create<SubscribingMediator, LifecycleView>(_entities.CreateEntity(), _view);
            Assert.That(_bus.GetSubscriberCount<Ping>(), Is.EqualTo(3));

            Assert.Throws<InvalidOperationException>(() => registry.ReleaseAll());

            Assert.That(_bus.GetSubscriberCount<Ping>(), Is.EqualTo(0));
            Assert.That(registry.ActiveCount, Is.EqualTo(0));
            registry.Dispose();
        }

        [Test]
        public void ReleaseAll_WhenOnUnbindReleasesItself_DoesNotPoolTheDisposedMediator()
        {
            var registry = new MediatorRegistry(_container);
            var first = registry.Create<SelfReleasingMediator, LifecycleView>(_entities.CreateEntity(), _view);
            first.Registry = registry;

            registry.ReleaseAll();

            var next = registry.Create<SelfReleasingMediator, LifecycleView>(_entities.CreateEntity(), _view);
            Assert.That(next, Is.Not.SameAs(first), "a disposed mediator went back to the pool");
            Assert.That(next.IsBound, Is.True);
            registry.ReleaseAll();
            Assert.That(next.IsBound, Is.False);
            registry.Dispose();
        }

        [Test]
        public void ReleaseFromOnUnbind_DuringADirectUnbind_DoesNotPoolTheMediatorMidTeardown()
        {
            var registry = new MediatorRegistry(_container);
            var first = registry.Create<SelfReleasingMediator, LifecycleView>(_entities.CreateEntity(), _view);
            first.Registry = registry;

            first.Unbind();

            Assert.That(registry.ActiveCount, Is.EqualTo(0));
            var next = registry.Create<SelfReleasingMediator, LifecycleView>(_entities.CreateEntity(), _view);
            Assert.That(next, Is.Not.SameAs(first), "the mediator was pooled while its own teardown was running");
            registry.Dispose();
        }

        // Before the fix this recursed until the stack overflowed, which takes the editor down.
        [Test]
        public void UnbindFromOnUnbind_RunsTheTeardownOnce()
        {
            var registry = new MediatorRegistry(_container);
            var mediator = registry.Create<ReentrantUnbindMediator, LifecycleView>(_entities.CreateEntity(), _view);

            mediator.Unbind();

            Assert.That(mediator.UnbindCalls, Is.EqualTo(1));
            Assert.That(mediator.IsBound, Is.False);
            Assert.That(_bus.GetSubscriberCount<Ping>(), Is.EqualTo(0));
            registry.Dispose();
        }
    }
}
