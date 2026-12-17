using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.ECS.Reactive;

namespace Strada.Core.Tests.Tests.Runtime.ECS
{
    /// <summary>
    /// ECS-02 follow-up: what an OnRemove callback may do while its entity is being
    /// destroyed. Destroying the same entity again is a no-op (it used to recycle the index
    /// twice and drive the count negative); a component added back during the destroy is
    /// removed before the destroy completes.
    /// </summary>
    [TestFixture]
    public class ReactiveDestroyReentryTests
    {
        struct Tag : IComponent { public int Value; }
        struct Other : IComponent { public int Value; }

        private EntityManager _em;
        private ReactiveEntityManager _rem;

        [SetUp]
        public void SetUp()
        {
            _em = new EntityManager();
            _rem = new ReactiveEntityManager(_em);
        }

        [TearDown]
        public void TearDown()
        {
            _rem.Dispose();
            _em.Dispose();
        }

        [Test]
        public void DestroyingTheSameEntityFromOnRemove_IsANoOp()
        {
            var e = _rem.CreateEntity();
            _rem.AddReactiveComponent(e, new Tag());
            int removals = 0;
            _rem.GetReactiveStorage<Tag>().SubscribeOnRemove((idx, c) => { removals++; _rem.DestroyEntity(e); });

            _rem.DestroyEntity(e);

            Assert.That(removals, Is.EqualTo(1));
            Assert.That(_em.Exists(e), Is.False);
            Assert.That(_em.EntityCount, Is.EqualTo(0), "the count must not go negative");
            var next = _em.CreateEntity();
            Assert.That(_em.EntityCount, Is.EqualTo(1));
            Assert.That(_em.Exists(next), Is.True);
        }

        [Test]
        public void DestroyingAnotherEntityWhoseCallbackDestroysTheFirst_IsANoOp()
        {
            var a = _rem.CreateEntity();
            var b = _rem.CreateEntity();
            _rem.AddReactiveComponent(a, new Tag());
            _rem.AddReactiveComponent(b, new Other());
            _rem.GetReactiveStorage<Tag>().SubscribeOnRemove((idx, c) => _rem.DestroyEntity(b));
            _rem.GetReactiveStorage<Other>().SubscribeOnRemove((idx, c) => _rem.DestroyEntity(a));

            _rem.DestroyEntity(a);

            Assert.That(_em.Exists(a), Is.False);
            Assert.That(_em.Exists(b), Is.False);
            Assert.That(_em.EntityCount, Is.EqualTo(0));
        }

        [Test]
        public void ClearingTheWorldFromOnRemove_LeavesTheCountAtZero()
        {
            var e = _rem.CreateEntity();
            _rem.AddReactiveComponent(e, new Tag());
            _rem.GetReactiveStorage<Tag>().SubscribeOnRemove((idx, c) => _em.Clear());

            _rem.DestroyEntity(e);

            Assert.That(_em.EntityCount, Is.EqualTo(0), "Clear already zeroed the count; the outer destroy must not decrement again");
            var next = _em.CreateEntity();
            Assert.That(_em.Exists(next), Is.True);
            Assert.That(_em.EntityCount, Is.EqualTo(1));
        }

        [Test]
        public void ACallbackThatKeepsReAdding_IsCutOffAndTheComponentStillGoes()
        {
            var e = _rem.CreateEntity();
            _rem.AddReactiveComponent(e, new Tag());
            var tags = _rem.GetReactiveStorage<Tag>();
            int removals = 0;
            tags.SubscribeOnRemove((idx, c) => { removals++; _rem.AddReactiveComponent(e, new Tag { Value = removals }); });
            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error, new System.Text.RegularExpressions.Regex("keeps re-adding"));

            _rem.DestroyEntity(e);

            Assert.That(tags.Contains(e.Index), Is.False, "removed without notification after the pass limit");
            Assert.That(_em.Exists(e), Is.False);
        }

        [Test]
        public void AComponentAddedBackDuringDestroy_DoesNotSurviveTheEntity()
        {
            var e = _rem.CreateEntity();
            _rem.AddReactiveComponent(e, new Tag { Value = 1 });
            var tags = _rem.GetReactiveStorage<Tag>();
            bool readded = false;
            tags.SubscribeOnRemove((idx, c) =>
            {
                if (readded) return;
                readded = true;
                _rem.AddReactiveComponent(e, new Tag { Value = 2 });
                _rem.AddReactiveComponent(e, new Other { Value = 3 });
            });

            _rem.DestroyEntity(e);

            Assert.That(tags.Contains(e.Index), Is.False, "re-added during the destroy; must still be gone");
            Assert.That(_rem.GetReactiveStorage<Other>().Contains(e.Index), Is.False, "added to a storage created during the destroy");
            var next = _em.CreateEntity();
            Assert.That(next.Index, Is.EqualTo(e.Index));
            Assert.That(tags.Contains(next.Index), Is.False, "the next entity at this index must not inherit it");
        }
    }
}
