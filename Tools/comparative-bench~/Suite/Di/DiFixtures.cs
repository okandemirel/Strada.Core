namespace Strada.ComparativeBench.Di
{
    // The 4-level chain every container resolves: A → B → C → D (Reflex's own published
    // benchmark shape). Constructor injection only, no attributes, so no framework gets a
    // hint the others do not.
    public class ServiceD { public int Value = 4; }
    public class ServiceC { public ServiceD D; public ServiceC(ServiceD d) => D = d; }
    public class ServiceB { public ServiceC C; public ServiceB(ServiceC c) => C = c; }
    public class ServiceA { public ServiceB B; public ServiceA(ServiceB b) => B = b; }

    /// <summary>
    /// Counts its constructions: a scope checksum compares constructions with operations, so a
    /// cached instance, or one shared across scopes, cannot pass for fresh scoped work.
    /// </summary>
    public class ScopedDep
    {
        public static long Constructed;
        public readonly long Serial;
        public int Value = 1;
        public ScopedDep() { Serial = ++Constructed; }
    }

    // 100 distinct closed types for the build-cost scenario.
    public sealed class T0 { } public sealed class T1 { } public sealed class T2 { } public sealed class T3 { } public sealed class T4 { }
    public sealed class T5 { } public sealed class T6 { } public sealed class T7 { } public sealed class T8 { } public sealed class T9 { }
    public sealed class Svc<TA, TB> { public Svc(ServiceD d) { } }

    public static class ManyTypes
    {
        public static readonly System.Type[] Tags = { typeof(T0), typeof(T1), typeof(T2), typeof(T3), typeof(T4), typeof(T5), typeof(T6), typeof(T7), typeof(T8), typeof(T9) };
        // Built once and handed to every adapter. MakeGenericType costs about a microsecond
        // per type on Mono, so constructing this list inside a timed build body added ~114us
        // of reflection to each candidate — a constant that flattered whoever was slowest.
        private static readonly System.Type[] _hundred = Build();

        public static System.Type[] Hundred() => _hundred;

        private static System.Type[] Build()
        {
            var list = new System.Type[100];
            int i = 0;
            foreach (var a in Tags) foreach (var b in Tags) list[i++] = typeof(Svc<,>).MakeGenericType(a, b);
            return list;
        }
    }
}
