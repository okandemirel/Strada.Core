using System;
using System.Runtime.CompilerServices;

namespace Strada.Core.Pooling
{
    public abstract class PooledObject<T> : IPoolable<T>, IDisposable where T : PooledObject<T>
    {
        private ObjectPool<T> _pool;

        public bool IsPooled => _pool != null;

        void IPoolable<T>.SetPool(ObjectPool<T> pool) => _pool = pool;

        ObjectPool<T> IPoolable<T>.Pool => _pool;

        public virtual void OnSpawn() { }

        public virtual void OnDespawn() { }

        /// <summary>
        /// Returns this instance to the pool it was spawned from. Does nothing once the pool
        /// has let the instance go (it was discarded because the pool was full, or the pool
        /// was cleared or disposed): <see cref="IsPooled"/> is false from then on.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void ReturnToPool()
        {
            _pool?.Despawn((T)this);
        }

        /// <summary>Same as <see cref="ReturnToPool"/>, so a pooled object can sit in a <c>using</c>.</summary>
        public void Dispose()
        {
            ReturnToPool();
        }
    }

    /// <summary>
    /// Returns the instance to its pool when disposed. Disposing a copy of the handle a second
    /// time is harmless for an instance the pool still holds (it is already idle) and for an
    /// <see cref="IPoolable{T}"/> the pool has discarded (it no longer belongs to the pool).
    /// For a plain class the pool cannot tell a discarded instance from a foreign one, so
    /// dispose each handle once.
    /// </summary>
    public readonly struct PooledHandle<T> : IDisposable where T : class
    {
        private readonly T _instance;
        private readonly ObjectPool<T> _pool;

        public T Value => _instance;

        internal PooledHandle(T instance, ObjectPool<T> pool)
        {
            _instance = instance;
            _pool = pool;
        }

        public void Dispose()
        {
            _pool?.Despawn(_instance);
        }

        public static implicit operator T(PooledHandle<T> handle) => handle._instance;
    }

    public static class ObjectPoolExtensions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static PooledHandle<T> SpawnScoped<T>(this ObjectPool<T> pool) where T : class
        {
            return new PooledHandle<T>(pool.Spawn(), pool);
        }
    }
}
