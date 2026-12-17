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
    /// Source-generated constructor calls for types registered with a plain
    /// <c>Register&lt;T&gt;</c> (and the other generic registration calls), so a runtime that
    /// does not compile code at run time (IL2CPP) builds them with a typed <c>new</c> instead of
    /// <c>ConstructorInfo.Invoke</c>.
    /// </summary>
    /// <remarks>
    /// <para>Only the constructor call is replaced. The container still chooses the constructor,
    /// resolves every argument (from its own tables, so a missing dependency, a registered
    /// instance and a scope are handled exactly as before), guards against cycles, injects
    /// <c>[Inject]</c> members and runs <c>[PostConstruct]</c>; the generated call receives the
    /// resolved arguments in constructor order and wraps a throwing constructor in the
    /// <see cref="System.Reflection.TargetInvocationException"/> reflection raises.</para>
    /// <para>A call is used only when <paramref name="parameterTypes"/> are exactly the parameter
    /// types of the constructor the container itself selects for the type; any other is ignored
    /// and the type keeps being built by reflection, as is a constructor with a parameter that
    /// can hold <see cref="Type.Missing"/> (object, for one), which reflection treats as "use
    /// the default". Intended for the source-generated initializer.</para>
    /// </remarks>
    public static class GeneratedConstructors
    {
        /// <summary>
        /// Registers the constructor call for <paramref name="type"/>. <paramref name="construct"/>
        /// receives the arguments in parameter order. A later call replaces an earlier one.
        /// </summary>
        public static void Register(Type type, Func<object[], object> construct, params Type[] parameterTypes)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            if (construct == null) throw new ArgumentNullException(nameof(construct));
            // Copied: the caller keeps its array, and the plan compares against this one later.
            var copy = parameterTypes == null || parameterTypes.Length == 0 ? Type.EmptyTypes : (Type[])parameterTypes.Clone();
            GeneratedConstructorTable.Set(type, new GeneratedConstructorTable.Entry(construct, copy));
        }

        /// <summary>Removes the constructor call registered for <paramref name="type"/>, if any.</summary>
        public static void Clear(Type type)
        {
            if (type == null) throw new ArgumentNullException(nameof(type));
            GeneratedConstructorTable.Remove(type);
        }
    }

    /// <summary>
    /// The generated constructor calls by type. A constructor plan reads its entry once, when it
    /// is published; a registration made after that is handed to the plan directly, so neither a
    /// Build() nor a resolve ever looks here. Publishing a plan and changing an entry hold the
    /// same lock, so a call registered or cleared while a plan is being published is never lost
    /// and never outlives its Clear.
    /// </summary>
    internal static class GeneratedConstructorTable
    {
        internal sealed class Entry
        {
            public readonly Func<object[], object> Construct;
            public readonly Type[] ParameterTypes;
            public Entry(Func<object[], object> construct, Type[] parameterTypes) { Construct = construct; ParameterTypes = parameterTypes; }
        }

        private static readonly System.Collections.Generic.Dictionary<Type, Entry> ByType = new System.Collections.Generic.Dictionary<Type, Entry>();
        private static readonly object Lock = new object();

        /// <summary>Tests only: runs after a plan is made and before it is published, on the publishing thread.</summary>
        internal static Action<Type> BeforePlanPublishedForTests;

        internal static void Set(Type type, Entry entry)
        {
            lock (Lock)
            {
                ByType[type] = entry;
                TypeRegistry.PlanIfKnown(type)?.UseGeneratedConstructor(entry);
            }
        }

        internal static void Remove(Type type)
        {
            lock (Lock)
            {
                ByType.Remove(type);
                TypeRegistry.PlanIfKnown(type)?.UseGeneratedConstructor(null);
            }
        }

        /// <summary>
        /// Publishes <paramref name="plan"/> into <paramref name="slot"/> unless another plan got
        /// there first, with the type's current call attached; returns the published plan. Once
        /// per type, so the lock costs nothing on a resolve.
        /// </summary>
        internal static Container.ConstructorPlan Publish(Type type, ref Container.ConstructorPlan slot, Container.ConstructorPlan plan)
        {
            BeforePlanPublishedForTests?.Invoke(type);
            lock (Lock)
            {
                var published = Volatile.Read(ref slot);
                if (published != null) return published;
                plan.UseGeneratedConstructor(ByType.TryGetValue(type, out var entry) ? entry : null);
                Volatile.Write(ref slot, plan);
                return plan;
            }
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
