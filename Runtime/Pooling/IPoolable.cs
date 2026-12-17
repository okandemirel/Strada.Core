namespace Strada.Core.Pooling
{
    public interface IPoolable
    {
        void OnSpawn();
        void OnDespawn();
    }

    /// <summary>
    /// A pooled object that knows its pool. The pool calls <see cref="SetPool"/> with itself
    /// when it creates the instance, and with <c>null</c> when it lets the instance go for
    /// good (the pool was full, cleared or disposed); an implementation must accept both.
    /// <see cref="Pool"/> is how the pool tells its own instances from another pool's: an
    /// instance whose Pool is a different pool is left alone, and one whose Pool is null has
    /// already been discarded, so returning it again does nothing.
    /// </summary>
    public interface IPoolable<T> : IPoolable where T : class
    {
        void SetPool(ObjectPool<T> pool);

        /// <summary>The pool this instance currently belongs to, or null once it has been discarded.</summary>
        ObjectPool<T> Pool { get; }
    }
}
