using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using NUnit.Framework;
using Strada.Core.DI;

namespace Strada.Core.Tests.Tests.Runtime.DI
{
    /// <summary>
    /// TypeRegistry.MetaOf, the one Type-keyed lookup of a registration, answers a type it has
    /// seen from a table read without locks or barriers. Whatever that table holds, every
    /// caller must get the one TypeMeta of its type, and a type seen once must not go back to
    /// the locked path.
    /// </summary>
    [TestFixture]
    public sealed class TypeRegistryLookupTests
    {
        private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
        private static readonly Type Registry = typeof(ContainerBuilder).Assembly.GetType("Strada.Core.DI.TypeRegistry");
        private static readonly MethodInfo MetaOfMethod = Registry.GetMethod("MetaOf", Any);
        private static readonly FieldInfo MetaType = typeof(ContainerBuilder).Assembly.GetType("Strada.Core.DI.TypeMeta").GetField("Type", Any);
        private static readonly FieldInfo SlowLookups = Registry.GetField("SlowLookupsForTests", Any);

        private static object MetaOf(Type type) => MetaOfMethod.Invoke(null, new object[] { type });
        private static bool InTable(Type type) => (bool)Registry.GetMethod("InTableForTests", Any).Invoke(null, new object[] { type });
        // (reachable nodes, inserted nodes, bucket count), read from the table itself.
        private static (int Reachable, int Inserted, int Buckets) TableState()
        {
            var t = Registry.GetMethod("TableStateForTests", Any).Invoke(null, null);
            var f = t.GetType();
            return ((int)f.GetField("Item1").GetValue(t), (int)f.GetField("Item2").GetValue(t), (int)f.GetField("Item3").GetValue(t));
        }

        // The table itself, not the dictionary behind it: every insert reachable, every type
        // looked up present, and the bucket array grown with its contents.
        private static void AssertTableHolds(Type[] types)
        {
            foreach (var t in types) Assert.That(InTable(t), Is.True, "not in the identity table: " + t.FullName);
            var state = TableState();
            Assert.That(state.Reachable, Is.EqualTo(state.Inserted), "nodes reachable from the table");
            Assert.That(state.Buckets, Is.GreaterThanOrEqualTo(state.Inserted), "the table did not grow with its contents");
        }
        private static int SlowLookupCount => (int)SlowLookups.GetValue(null);

        // Several thousand distinct types, far more than the table starts with, so it grows
        // and its buckets hold several types each.
        private static Type[] ManyTypes() =>
            typeof(object).Assembly.GetTypes().Where(t => t != null).Take(3000).ToArray();

        [Test]
        public void EveryType_GetsItsOwnMeta_TheSameOneEachTime_AcrossGrowth()
        {
            var types = ManyTypes();
            Assert.That(types.Length, Is.GreaterThan(1000));
            var first = new object[types.Length];
            for (int i = 0; i < types.Length; i++)
            {
                first[i] = MetaOf(types[i]);
                Assert.That(MetaType.GetValue(first[i]), Is.SameAs(types[i]), types[i].FullName);
            }
            for (int i = 0; i < types.Length; i++)
                Assert.That(MetaOf(types[i]), Is.SameAs(first[i]), types[i].FullName);
            Assert.That(first.Distinct().Count(), Is.EqualTo(types.Length));
            AssertTableHolds(types);
        }

        [Test]
        public void ATypeSeenOnce_IsAnsweredWithoutTheLockedPath()
        {
            var types = ManyTypes();
            foreach (var t in types) MetaOf(t);
            int before = SlowLookupCount;
            foreach (var t in types) MetaOf(t);
            Assert.That(SlowLookupCount, Is.EqualTo(before), "a type already looked up went back to the locked path");
        }

        [Test]
        public void ConcurrentFirstLookups_AgreeOnOneMetaPerType()
        {
            // Types no other test looks up, so on a first run the first lookups really race.
            var types = typeof(System.Linq.Enumerable).Assembly.GetTypes().Where(t => t != null).Take(400).ToArray();
            Assert.That(types.Length, Is.GreaterThan(100));
            // Each thread walks forward or backward from its own offset: every index once, in
            // an order of its own.

            const int Threads = 4;
            var results = new object[Threads][];
            var start = new ManualResetEventSlim(false);
            var threads = new List<Thread>();
            for (int k = 0; k < Threads; k++)
            {
                int id = k;
                var thread = new Thread(() =>
                {
                    var mine = new object[types.Length];
                    start.Wait();
                    // Each thread walks the types in its own order.
                    int n = types.Length, offset = id * n / Threads;
                    for (int j = 0; j < n; j++)
                    {
                        int i = (id % 2 == 0 ? offset + j : offset - j + n) % n;
                        mine[i] = MetaOf(types[i]);
                    }
                    results[id] = mine;
                });
                threads.Add(thread);
                thread.Start();
            }
            start.Set();
            foreach (var thread in threads) Assert.That(thread.Join(30000), Is.True);

            for (int i = 0; i < types.Length; i++)
            {
                Assert.That(MetaType.GetValue(results[0][i]), Is.SameAs(types[i]));
                for (int k = 1; k < Threads; k++)
                    Assert.That(results[k][i], Is.SameAs(results[0][i]), $"type {i}, thread {k}");
                Assert.That(MetaOf(types[i]), Is.SameAs(results[0][i]));
            }
            AssertTableHolds(types);
        }

        [Test]
        public void ATypeThatIsOnlyEqualToAnother_IsKeptByTheTableOnlyIfTheDictionaryKeysIt()
        {
            // A TypeDelegator equals the type it wraps, and wrappers equal each other. The
            // dictionary keys at most one of them (which one depends on the runtime's Equals)
            // and answers every other with that key's meta. The table must hold no Type the
            // dictionary does not: otherwise each wrapper a caller ever passed stays alive.
            MetaOf(typeof(WrappedProbe));
            int before = TableState().Inserted;
            int keyedByDictionary = 0;
            for (int i = 0; i < 1000; i++)
            {
                var wrapper = new TypeDelegator(typeof(WrappedProbe));
                bool keyed = ReferenceEquals(MetaType.GetValue(MetaOf(wrapper)), wrapper);
                if (keyed) keyedByDictionary++;
                Assert.That(InTable(wrapper), Is.EqualTo(keyed), $"wrapper {i}");
            }
            Assert.That(keyedByDictionary, Is.LessThanOrEqualTo(1));
            Assert.That(TableState().Inserted - before, Is.EqualTo(keyedByDictionary));
        }

        private sealed class WrappedProbe { }

        [Test]
        public void ANullType_IsRefused_WithArgumentNullException()
        {
            var ex = Assert.Throws<TargetInvocationException>(() => MetaOf(null));
            Assert.That(ex.InnerException, Is.InstanceOf<ArgumentNullException>());
        }
    }
}
