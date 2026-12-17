using NUnit.Framework;
using Strada.Core.Pooling;

namespace Strada.Core.Tests.Tests.Runtime.Pooling
{
    [TestFixture]
    public sealed class ObjectPoolTests
    {
        private sealed class TestPoolable : IPoolable, System.IDisposable
        {
            public int SpawnCount;
            public int DespawnCount;
            public int DisposeCount;
            public bool IsActive;

            public void Dispose() => DisposeCount++;

            public void OnSpawn()
            {
                SpawnCount++;
                IsActive = true;
            }

            public void OnDespawn()
            {
                DespawnCount++;
                IsActive = false;
            }
        }

        // M10-33: the pool never holds more idle instances than its maxSize, prewarmed or not.
        [Test]
        public void Prewarm_StopsAtMaxSize()
        {
            var pool = new ObjectPool<TestPoolable>(() => new TestPoolable(), initialSize: 5, maxSize: 2);
            Assert.AreEqual(2, pool.AvailableCount, "the constructor's initialSize is capped");
            Assert.AreEqual(2, pool.TotalCreated);

            pool.Prewarm(3);
            Assert.AreEqual(2, pool.AvailableCount, "a later Prewarm is capped too");
            Assert.AreEqual(2, pool.TotalCreated);
            Assert.AreEqual(0, pool.ActiveCount);
        }

        [Test]
        public void Spawn_ReturnsNewInstance_WhenPoolEmpty()
        {
            // M09-72: initialSize 4 prewarmed the pool, so this spawn came from it and the
            // "pool empty" path was never reached.
            var created = 0;
            var pool = new ObjectPool<TestPoolable>(() => { created++; return new TestPoolable(); }, 0);
            Assert.AreEqual(0, pool.AvailableCount);

            var instance = pool.Spawn();

            Assert.IsNotNull(instance);
            Assert.AreEqual(1, created, "an empty pool calls its factory");
            Assert.AreEqual(1, instance.SpawnCount);
        }

        [Test]
        public void Spawn_ReusesInstance_AfterDespawn()
        {
            var pool = new ObjectPool<TestPoolable>(() => new TestPoolable(), 4);

            var first = pool.Spawn();
            pool.Despawn(first);
            var second = pool.Spawn();

            Assert.AreSame(first, second);
            Assert.AreEqual(2, first.SpawnCount);
        }

        [Test]
        public void Despawn_CallsOnDespawn()
        {
            var pool = new ObjectPool<TestPoolable>(() => new TestPoolable(), 4);

            var instance = pool.Spawn();
            pool.Despawn(instance);

            Assert.AreEqual(1, instance.DespawnCount);
            Assert.IsFalse(instance.IsActive);
        }

        [Test]
        public void Prewarm_CreatesInstances()
        {
            var createCount = 0;
            var pool = new ObjectPool<TestPoolable>(() =>
            {
                createCount++;
                return new TestPoolable();
            }, 0);

            pool.Prewarm(5);

            Assert.AreEqual(5, createCount);
            Assert.AreEqual(5, pool.AvailableCount);
        }

        [Test]
        public void Clear_DisposesAllPooledInstances()
        {
            var made = new System.Collections.Generic.List<TestPoolable>();
            var pool = new ObjectPool<TestPoolable>(() => { var x = new TestPoolable(); made.Add(x); return x; }, 4);

            var a = pool.Spawn();
            var b = pool.Spawn();
            pool.Despawn(a);
            pool.Despawn(b);
            pool.Clear();

            Assert.AreEqual(0, pool.AvailableCount);
            // M09-72: the count alone passed for a Clear that dropped instances undisposed.
            Assert.AreEqual(4, made.Count);
            foreach (var p in made)
                Assert.AreEqual(1, p.DisposeCount, "every pooled instance is disposed exactly once");
        }

        [Test]
        public void ActiveCount_TracksCorrectly()
        {
            var pool = new ObjectPool<TestPoolable>(() => new TestPoolable(), 0);

            var a = pool.Spawn();
            var b = pool.Spawn();
            Assert.AreEqual(2, pool.ActiveCount);

            pool.Despawn(a);
            Assert.AreEqual(1, pool.ActiveCount);

            pool.Despawn(b);
            Assert.AreEqual(0, pool.ActiveCount);
        }

        // --- the framework's own PooledObject<T>, whose Dispose IS ReturnToPool -------------------
        // RT-01: a full pool discarding a PooledObject called Dispose, which called Despawn,
        // which found the instance not in the pool, ran OnDespawn again, found the pool still
        // full, called Dispose again... The fixture caps the recursion so the red state of this
        // test reports a failure instead of taking the test runner down with a stack overflow.

        private sealed class Pooled : PooledObject<Pooled>
        {
            public int Spawns;
            public int Despawns;

            public override void OnSpawn() => Spawns++;

            public override void OnDespawn()
            {
                Despawns++;
                if (Despawns > 8)
                    throw new System.InvalidOperationException("OnDespawn re-entered: Despawn -> Dispose -> ReturnToPool -> Despawn");
            }
        }

        private sealed class DisposableItem : System.IDisposable
        {
            public int Disposals;
            public void Dispose() => Disposals++;
        }

        [Test]
        public void FullPool_DiscardingAPooledObject_DoesNotRecurse()
        {
            var pool = new ObjectPool<Pooled>(() => new Pooled(), 0, maxSize: 1);

            var a = pool.Spawn();
            var b = pool.Spawn();
            a.ReturnToPool();          // fills the pool
            b.ReturnToPool();          // pool full: b is discarded

            Assert.AreEqual(1, b.Despawns, "OnDespawn must run exactly once for the discarded instance");
            Assert.IsFalse(b.IsPooled, "a discarded instance no longer belongs to the pool");
            Assert.IsTrue(a.IsPooled);
            Assert.AreEqual(1, pool.AvailableCount);
            Assert.AreEqual(0, pool.ActiveCount);
        }

        [Test]
        public void DiscardedPooledObject_ReturnToPoolAgain_IsANoOp()
        {
            var pool = new ObjectPool<Pooled>(() => new Pooled(), 0, maxSize: 1);

            var a = pool.Spawn();
            var b = pool.Spawn();
            a.ReturnToPool();
            b.ReturnToPool();
            b.ReturnToPool();
            b.Dispose();

            Assert.AreEqual(1, b.Despawns);
            Assert.AreEqual(1, pool.AvailableCount);
            Assert.AreEqual(0, pool.ActiveCount);
        }

        [Test]
        public void Clear_DetachesIdlePooledObjects_WithoutRunningOnDespawnAgain()
        {
            var pool = new ObjectPool<Pooled>(() => new Pooled(), 0, maxSize: 4);

            var a = pool.Spawn();
            a.ReturnToPool();
            Assert.AreEqual(1, a.Despawns);

            pool.Clear();

            Assert.IsFalse(a.IsPooled);
            Assert.AreEqual(1, a.Despawns, "an idle instance was already reset when it went idle");
            Assert.AreEqual(0, pool.AvailableCount);
            Assert.AreEqual(0, pool.TotalCreated);
        }

        [Test]
        public void Dispose_DetachesIdlePooledObjects()
        {
            var pool = new ObjectPool<Pooled>(() => new Pooled(), 2, maxSize: 4);

            var a = pool.Spawn();
            a.ReturnToPool();
            pool.Dispose();

            Assert.IsFalse(a.IsPooled);
            Assert.AreEqual(0, pool.AvailableCount);
        }

        [Test]
        public void FullPool_DiscardingAPlainDisposable_DisposesItOnce()
        {
            var pool = new ObjectPool<DisposableItem>(() => new DisposableItem(), 0, maxSize: 1);

            var a = pool.Spawn();
            var b = pool.Spawn();
            pool.Despawn(a);
            pool.Despawn(b);

            Assert.AreEqual(0, a.Disposals, "the retained instance is not disposed");
            Assert.AreEqual(1, b.Disposals, "the discarded instance is disposed exactly once");
        }

        [Test]
        public void Clear_DisposesPlainDisposablesOnce()
        {
            var pool = new ObjectPool<DisposableItem>(() => new DisposableItem(), 0, maxSize: 4);

            var a = pool.Spawn();
            pool.Despawn(a);
            pool.Clear();
            pool.Clear();

            Assert.AreEqual(1, a.Disposals);
        }

        [Test]
        public void AnotherPoolsInstance_IsLeftToItsOwner()
        {
            var owner = new ObjectPool<Pooled>(() => new Pooled(), 0, maxSize: 1);
            var other = new ObjectPool<Pooled>(() => new Pooled(), 0, maxSize: 1);
            other.Despawn(other.Spawn());          // other is full

            var x = owner.Spawn();
            other.Despawn(x);                       // wrong pool, and it is full

            Assert.IsTrue(x.IsPooled, "x still belongs to its owner");
            Assert.AreEqual(0, x.Despawns, "the wrong pool must not reset it");
            Assert.AreEqual(1, owner.ActiveCount);
            Assert.AreEqual(1, other.AvailableCount);

            x.ReturnToPool();
            Assert.AreEqual(0, owner.ActiveCount);
            Assert.AreEqual(1, x.Despawns);
        }

        [Test]
        public void CopiedHandle_DisposedTwice_AfterDiscard_IsIdempotent()
        {
            var pool = new ObjectPool<Pooled>(() => new Pooled(), 0, maxSize: 1);
            var filler = pool.Spawn();
            var handle = pool.SpawnScoped();
            var copy = handle;
            var instance = handle.Value;
            pool.Despawn(filler);                   // pool is full now

            handle.Dispose();                       // discarded
            copy.Dispose();                         // must be a no-op

            Assert.AreEqual(1, instance.Despawns);
            Assert.IsFalse(instance.IsPooled);
            Assert.AreEqual(1, pool.AvailableCount);
            Assert.AreEqual(0, pool.ActiveCount);
            Assert.AreEqual(1, pool.TotalCreated);
        }

        // An IPoolable<T> that is not a PooledObject: the detach contract (SetPool(null)) is
        // part of the interface, not of the framework base class.
        private sealed class Custom : IPoolable<Custom>, System.IDisposable
        {
            public ObjectPool<Custom> Pool { get; private set; }
            public int Despawns;
            public int Disposals;
            public void SetPool(ObjectPool<Custom> pool) => Pool = pool;
            public void OnSpawn() { }
            public void OnDespawn() => Despawns++;
            public void Dispose() => Disposals++;
        }

        [Test]
        public void CustomPoolable_IsDetachedThenDisposed_WhenDiscarded()
        {
            var pool = new ObjectPool<Custom>(() => new Custom(), 0, maxSize: 1);
            var a = pool.Spawn();
            var b = pool.Spawn();
            pool.Despawn(a);
            pool.Despawn(b);

            Assert.IsNull(b.Pool);
            Assert.AreEqual(1, b.Despawns);
            Assert.AreEqual(1, b.Disposals);
            Assert.AreSame(pool, a.Pool);
        }
    }
}
