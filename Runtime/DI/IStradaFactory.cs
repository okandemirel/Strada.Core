using System;
using System.Threading;

namespace Strada.Core.DI
{
    /// <summary>
    /// Holds the source-generated direct factory delegate for a given service type.
    /// </summary>
    /// <remarks>
    /// This class is intended to be populated by the source-generated
    /// <c>StradaGeneratedInitializer</c>. External callers should register services via
    /// <see cref="IContainerBuilder.Register{T}"/> instead of calling <see cref="Register"/>
    /// directly — direct registration bypasses container lifetime tracking.
    /// </remarks>
    public static class DirectFactory<T> where T : class
    {
        private static Func<IContainer, T> _delegate;

        /// <summary>Gets the registered factory, or null if none is registered.</summary>
        internal static Func<IContainer, T> Get() => Volatile.Read(ref _delegate);

        /// <summary>
        /// Registers a direct factory for <typeparamref name="T"/>. Intended for the
        /// source-generated registry initializer. Subsequent calls overwrite the previous
        /// factory.
        /// </summary>
        public static void Register(Func<IContainer, T> factory)
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            Volatile.Write(ref _delegate, factory);
            DirectFactoryTable.Set(typeof(T), c => factory(c));
        }

        /// <summary>Clears the registered factory. Used at container disposal / test teardown.</summary>
        public static void Clear()
        {
            Volatile.Write(ref _delegate, null);
            DirectFactoryTable.Remove(typeof(T));
        }
    }

    /// <summary>
    /// The same generated factories keyed by <see cref="Type"/>, so a container being built
    /// can look one up without MakeGenericMethod + Invoke per registration — which cost more
    /// at Build() than the factory saved at resolve time.
    /// </summary>
    internal static class DirectFactoryTable
    {
        private static readonly System.Collections.Generic.Dictionary<Type, Func<IContainer, object>> ByType = new System.Collections.Generic.Dictionary<Type, Func<IContainer, object>>();
        private static readonly object Lock = new object();

        // Not volatile: every registration of a build reads it, and on IL2CPP a volatile read is
        // the load plus an out-of-line full memory barrier. It only says whether taking the lock
        // can find anything. A non-zero count, stale or not, leads into the lock, which answers
        // exactly; zero is what a project without generated factories always reads. A factory
        // set on another thread while this one builds was already a race with or without the
        // barrier, which orders reads and does not make another thread's write arrive sooner.
        private static int _count;

        internal static void Set(Type type, Func<IContainer, object> factory) { lock (Lock) { ByType[type] = factory; Volatile.Write(ref _count, ByType.Count); } }
        internal static void Remove(Type type) { lock (Lock) { ByType.Remove(type); Volatile.Write(ref _count, ByType.Count); } }
        internal static bool TryGet(Type type, out Func<IContainer, object> factory)
        {
            // A project without generated factories (or a test) pays no lock per registration.
            if (_count == 0) { factory = null; return false; }
            lock (Lock) return ByType.TryGetValue(type, out factory);
        }
    }
}
