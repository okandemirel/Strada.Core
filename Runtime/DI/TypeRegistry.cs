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

        // A read-only view of _typeCache, keyed by reference identity, for the canonical types
        // already looked up. A ConcurrentDictionary lookup is, on IL2CPP, three full memory
        // barriers (each a volatile read compiled to a load plus an out-of-line fence) and
        // three virtual or interface calls to hash and compare a RuntimeType; a hundred-type
        // build made one per registration. This table costs one acquire read.
        //
        // Copy-on-write: a table (the bucket array and every node reachable from it) is never
        // written after it is published, and it is published by one release write of _table.
        // A reader's one Volatile.Read of _table therefore sees every node and field it can
        // reach, under the CLI model and under IL2CPP's C++ model alike; nodes an older table
        // shares were published by an earlier release write of _table, ordered before this one.
        // Writers serialise on _tableLock, copy the bucket array, prepend one node and publish.
        // A miss, including a type a racing thread is adding right now, falls back to
        // _typeCache, which stays the one source of TypeMeta instances: this table holds only
        // what _typeCache returned, so both answer alike for every key.
        private sealed class Node
        {
            internal readonly Type Key;
            internal readonly TypeMeta Meta;
            internal readonly Node Next;
            internal Node(Type key, TypeMeta meta, Node next) { Key = key; Meta = meta; Next = next; }
        }

        private static Node[] _table = new Node[256];
        private static int _nodeCount;                       // under _tableLock
        private static readonly object _tableLock = new object();

        /// <summary>Test hook: lookups that missed the identity table and took the locked path.</summary>
        internal static int SlowLookupsForTests;

        /// <summary>The cached facts of <paramref name="type"/>; created empty on first use, filled lazily.</summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static TypeMeta MetaOf(Type type)
        {
            var table = Volatile.Read(ref _table);
            // Identity hash: a RuntimeType's Equals is reference equality, so the type itself
            // is the key. A null type hashes to 0, misses, and is refused by _typeCache.
            for (var node = table[RuntimeHelpers.GetHashCode(type) & (table.Length - 1)]; node != null; node = node.Next)
                if (ReferenceEquals(node.Key, type))
                    return node.Meta;
            return MetaOfSlow(type);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static TypeMeta MetaOfSlow(Type type)
        {
            Interlocked.Increment(ref SlowLookupsForTests);
            var meta = _typeCache.TryGetValue(type, out var found) ? found : _typeCache.GetOrAdd(type, static t => new TypeMeta(t));
            // Only the type the dictionary keeps as its key goes into the table. A Type that is
            // merely equal to it (a TypeDelegator around it, say) stays with the dictionary,
            // which holds none of them: the table would keep every such wrapper alive forever.
            if (!ReferenceEquals(meta.Type, type)) return meta;
            lock (_tableLock)
            {
                var table = _table;
                int hash = RuntimeHelpers.GetHashCode(type);
                for (var node = table[hash & (table.Length - 1)]; node != null; node = node.Next)
                    if (ReferenceEquals(node.Key, type))
                        return meta;

                Node[] next;
                if (_nodeCount >= table.Length)
                {
                    next = new Node[table.Length * 2];
                    for (int i = 0; i < table.Length; i++)
                        for (var node = table[i]; node != null; node = node.Next)
                        {
                            int slot = RuntimeHelpers.GetHashCode(node.Key) & (next.Length - 1);
                            next[slot] = new Node(node.Key, node.Meta, next[slot]);
                        }
                }
                else
                {
                    next = (Node[])table.Clone();
                }
                int index = hash & (next.Length - 1);
                next[index] = new Node(type, meta, next[index]);
                _nodeCount++;
                Volatile.Write(ref _table, next);
            }
            return meta;
        }

        /// <summary>Test hook: (nodes reachable from the published table, nodes inserted, bucket count).</summary>
        internal static (int Reachable, int Inserted, int Buckets) TableStateForTests()
        {
            lock (_tableLock)
            {
                var table = Volatile.Read(ref _table);
                int reachable = 0;
                for (int i = 0; i < table.Length; i++)
                    for (var node = table[i]; node != null; node = node.Next) reachable++;
                return (reachable, _nodeCount, table.Length);
            }
        }

        /// <summary>Test hook: whether the published table itself holds <paramref name="type"/>, never consulting the dictionary.</summary>
        internal static bool InTableForTests(Type type)
        {
            var table = Volatile.Read(ref _table);
            for (var node = table[RuntimeHelpers.GetHashCode(type) & (table.Length - 1)]; node != null; node = node.Next)
                if (ReferenceEquals(node.Key, type)) return true;
            return false;
        }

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
        // _id and _facts are read with plain loads. On IL2CPP a Volatile.Read is the load plus
        // an out-of-line full memory barrier, and a registration asked these questions four
        // times. Neither needs it: each is a single int, a complete answer by itself that
        // publishes nothing else, written once (racing writers write the same answer, or the
        // CAS keeps the first), so a reader sees 0, and computes or allocates through the
        // path that publishes it, or the final value. _plan is a reference to an object with
        // fields of its own, so it keeps its acquire read.
        internal int Id
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get
            {
                int id = _id;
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
                int facts = _facts;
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
