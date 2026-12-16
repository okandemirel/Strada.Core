using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Strada.Core.DI
{
    internal static class TypeRegistry
    {
        private const int MaxTypeCount = 8192;
        private static int _nextId;
        // One entry per type, holding everything the container asks about a type more than
        // once: its id, the registration checks and its constructor plan. A build used to hash
        // each registered Type into three process-wide tables (ids, registration facts,
        // constructor plans); it now finds all three behind the one lookup its Register call
        // makes anyway.
        private static readonly ConcurrentDictionary<Type, TypeMeta> _typeCache = new();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int GetId<T>() => TypeId<T>.Id;

        public static int GetId(Type type)
        {
            // Validated before anything dereferences `type`: the value-type guard below reads
            // type.IsValueType, so a null argument surfaced as NullReferenceException instead
            // of the ArgumentNullException every caller documents.
            if (type == null)
                throw new ArgumentNullException(nameof(type));

            // IL2CPP shares generic code only for reference-type arguments, so MakeGenericType on a
            // value type that was never statically instantiated throws ExecutionEngineException.
            // Every public Resolve<T>/IsRegistered<T> is constrained to class; only the Type-taking
            // overloads can get here with a struct. Hand back an id above any possible _maxTypeId so
            // callers take their normal "not registered" path instead of crashing the player.
            var meta = MetaOf(type);
            if (meta.IsValueType)
                return int.MaxValue;

            // Allocated straight from the counter. This used to instantiate TypeId<T> through
            // MakeGenericType + GetField + GetValue for every new Type — tens of microseconds
            // each, and the largest single cost of a cold container build. TypeId<T> now
            // reads its id from the same cache, so the two paths cannot disagree.
            return meta.Id;
        }

        /// <summary>The cached facts of <paramref name="type"/>; created empty on first use, filled lazily.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TypeMeta MetaOf(Type type) =>
            _typeCache.TryGetValue(type, out var meta) ? meta : _typeCache.GetOrAdd(type, static t => new TypeMeta(t));

        /// <summary>The constructor plan of <paramref name="type"/> if one was already made, else null; creates nothing.</summary>
        internal static Container.ConstructorPlan PlanIfKnown(Type type) =>
            _typeCache.TryGetValue(type, out var meta) ? meta.PlanIfKnown : null;

        internal static int AllocateId()
        {
            // Reserve with a CAS rather than an unconditional Increment: a plain Increment advances
            // _nextId even when the bound check then fails, so once the limit is hit the counter runs
            // away and no id can ever be handed out again for the rest of the process.
            while (true)
            {
                int current = Volatile.Read(ref _nextId);
                if (current >= MaxTypeCount)
                    throw new InvalidOperationException(
                        $"Maximum number of registered types ({MaxTypeCount}) exceeded");

                if (Interlocked.CompareExchange(ref _nextId, current + 1, current) == current)
                    return current + 1;
            }
        }

        private static class TypeId<T>
        {
            public static readonly int Id;

            static TypeId()
            {
                // Value types keep a private id (GetId(Type) refuses them); reference types
                // share the Type-keyed cache with GetId(Type).
                Id = typeof(T).IsValueType ? AllocateId() : GetId(typeof(T));
            }
        }
    }
    /// <summary>
    /// What the container knows about one type, process-wide, each part computed on first use:
    /// its <see cref="TypeRegistry"/> id, whether it can be registered, and its constructor
    /// plan. A Type-keyed lookup costs a hash per question; the builder asks once and keeps
    /// the answer.
    /// </summary>
    internal sealed class TypeMeta
    {
        [Flags]
        private enum Fact
        {
            None = 0,
            Open = 1,
            AbstractOrInterface = 2,
            ValueType = 4,
            Known = 8
        }

        internal readonly Type Type;
        private int _id;          // 0 until allocated: an id is only spent on a type that asks for one
        private int _facts;       // Fact bits, Known once computed
        private Container.ConstructorPlan _plan;

        internal TypeMeta(Type type) { Type = type; }

        /// <summary>The type's <see cref="TypeRegistry"/> id (reference types; value types are refused by <see cref="TypeRegistry.GetId(Type)"/>).</summary>
        internal int Id
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                int id = Volatile.Read(ref _id);
                return id != 0 ? id : AllocateId();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private int AllocateId()
        {
            // Two racing threads may each reserve one; the first to publish wins and the
            // other's number is never used, as with the GetOrAdd this replaced.
            int fresh = TypeRegistry.AllocateId();
            int prev = Interlocked.CompareExchange(ref _id, fresh, 0);
            return prev == 0 ? fresh : prev;
        }

        /// <summary>An open generic: a definition, an array of one, or a bare generic parameter.</summary>
        internal bool IsOpen => (Facts & (int)Fact.Open) != 0;

        internal bool IsAbstractOrInterface => (Facts & (int)Fact.AbstractOrInterface) != 0;

        internal bool IsValueType => (Facts & (int)Fact.ValueType) != 0;

        /// <summary>What <see cref="TypeRegistry.GetId(Type)"/> answers for this type, without hashing it again.</summary>
        internal int RegistryId => IsValueType ? int.MaxValue : Id;

        private int Facts
        {
            get
            {
                int facts = Volatile.Read(ref _facts);
                if (facts != 0) return facts;
                // ContainsGenericParameters without an IsGenericType guard: an array of an open
                // generic (List<>[]) and a bare generic parameter are open too, and neither is
                // IsGenericType, so guarding on it let them through to a later, worse failure.
                var f = Fact.Known;
                if (Type.IsGenericTypeDefinition || Type.ContainsGenericParameters) f |= Fact.Open;
                if (Type.IsAbstract || Type.IsInterface) f |= Fact.AbstractOrInterface;
                if (Type.IsValueType) f |= Fact.ValueType;
                Volatile.Write(ref _facts, (int)f);
                return (int)f;
            }
        }

        /// <summary>The plan if one was already made for this type, else null; never reflects.</summary>
        internal Container.ConstructorPlan PlanIfKnown => Volatile.Read(ref _plan);

        /// <summary>The type's constructor plan, made on first use. Throws as <see cref="Container.ConstructorPlan.For"/> does.</summary>
        internal Container.ConstructorPlan Plan
        {
            get
            {
                var plan = Volatile.Read(ref _plan);
                if (plan != null) return plan;
                // Idempotent: two racing threads build equal plans and the first one published is
                // kept. Published under the generated-call table's lock, with its call attached.
                plan = Container.ConstructorPlan.Create(Type);
                return GeneratedConstructorTable.Publish(Type, ref _plan, plan);
            }
        }
    }
}
