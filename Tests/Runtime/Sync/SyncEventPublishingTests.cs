using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.World;
using Strada.Core.Patterns;
using Strada.Core.Sync;
using UnityEngine;

namespace Strada.Core.Tests.Tests.Runtime.Sync
{
    /// <summary>
    /// M10-13: nothing in Core published the five sync events, and the only documented
    /// publisher built the entity with version 0, which never matches a live entity, so
    /// EntityMediator.OnComponentChanged never fired. ECSAdapter.PublishSyncEvents is the
    /// opt-in publisher.
    /// </summary>
    [TestFixture]
    public class SyncEventPublishingTests
    {
        public struct Hp : IComponent { public int Value; }

        public sealed class HpView : View { }

        public sealed class HpMediator : EntityMediator<HpView>
        {
            public int Seen;
            protected override void OnBind()
            {
                Seen = -1;
                OnComponentChanged<Hp>(e => Seen = e.NewValue.Value);
            }
            protected override void OnUnbind() { }
        }

        private World _world;
        private ECSAdapter _adapter;
        private readonly List<string> _events = new();
        private readonly List<SubscriptionToken> _tokens = new();

        [SetUp]
        public void SetUp()
        {
            _world = new ECSBuilder().Build();
            _adapter = new ECSAdapter(_world);
            _events.Clear();
            var bus = _world.EventBus;
            var em = _world.EntityManager;
            _tokens.Add(bus.Subscribe<EntityCreated>(e => _events.Add($"created {Live(e.Entity)}")));
            _tokens.Add(bus.Subscribe<EntityDestroyed>(e => _events.Add($"destroyed {e.Entity.Index}:{e.Entity.Version}")));
            _tokens.Add(bus.Subscribe<ComponentAdded<Hp>>(e => _events.Add($"added {e.Value.Value} {Live(e.Entity)}")));
            _tokens.Add(bus.Subscribe<ComponentChanged<Hp>>(e => _events.Add($"changed {e.OldValue.Value}->{e.NewValue.Value} {Live(e.Entity)}")));
            _tokens.Add(bus.Subscribe<ComponentRemoved<Hp>>(e => _events.Add($"removed {e.Value.Value} {Live(e.Entity)}")));

            string Live(Entity entity) => em.Exists(entity) ? "live" : "stale";
        }

        [TearDown]
        public void TearDown()
        {
            foreach (var t in _tokens) t.Dispose();
            _tokens.Clear();
            _adapter.Dispose();
        }

        [Test]
        public void Off_ByDefault_NothingIsPublished()
        {
            var e = _adapter.CreateEntity();
            _adapter.AddComponent(e, new Hp { Value = 1 });
            _adapter.SetComponent(e, new Hp { Value = 2 });
            _adapter.RemoveComponent<Hp>(e);
            _adapter.DestroyEntity(e);

            Assert.That(_events, Is.Empty);
        }

        [Test]
        public void On_EachAdapterWrite_PublishesItsEventWithTheLiveHandle()
        {
            _adapter.PublishSyncEvents = true;

            var e = _adapter.CreateEntity();
            _adapter.AddComponent(e, new Hp { Value = 1 });
            _adapter.SetComponent(e, new Hp { Value = 2 });
            _adapter.AddComponent(e, new Hp { Value = 3 });
            _adapter.RemoveComponent<Hp>(e);
            _adapter.RemoveComponent<Hp>(e);   // nothing to remove: no event
            _adapter.DestroyEntity(e);
            _adapter.DestroyEntity(e);         // already gone: no event
            _adapter.SetComponent(e, new Hp { Value = 9 });   // dead entity: silent, as before

            Assert.That(_events, Is.EqualTo(new[]
            {
                "created live",
                "added 1 live",
                "changed 1->2 live",
                "changed 2->3 live",
                "removed 3 live",
                $"destroyed {e.Index}:{e.Version}",   // the full original handle
            }));
        }

        [Test]
        public void On_AMediatorBoundToTheEntity_HearsTheChange()
        {
            _adapter.PublishSyncEvents = true;
            var builder = new ContainerBuilder();
            builder.RegisterInstance(_world.EntityManager);
            builder.RegisterInstance<IEventBus>(_world.EventBus);
            using var container = builder.Build();
            var go = new GameObject("hp view");
            try
            {
                var registry = new MediatorRegistry(container);
                var e = _adapter.CreateEntity();
                _adapter.AddComponent(e, new Hp { Value = 10 });
                var mediator = registry.Create<HpMediator, HpView>(e, go.AddComponent<HpView>());

                _adapter.SetComponent(e, new Hp { Value = 4 });

                Assert.That(mediator.Seen, Is.EqualTo(4));
                registry.Dispose();
            }
            finally
            {
                Object.DestroyImmediate(go);
            }
        }
    }
}
