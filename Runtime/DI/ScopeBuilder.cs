using System;
using System.Linq.Expressions;
using System.Reflection;
using System.Threading;

namespace Strada.Core.DI
{
    /// <summary>
    /// The registrations of one scope (see <see cref="IScopeBuilder"/>), kept by the scope as its
    /// lookup table once <c>configure</c> has returned.
    /// </summary>
    internal sealed class ScopeBuilder : IScopeBuilder
    {
        internal struct Entry
        {
            public int TypeId;
            public Type ServiceType;
            public Lifetime Lifetime;
            /// <summary>Null for an instance registration. Also the construction guard's key.</summary>
            public Func<IContainer, object> Factory;
            public object Instance;
            /// <summary>A transient the scope owns ([TrackTransientDisposal]).</summary>
            public bool TrackDisposal;
            /// <summary>
            /// A user factory, which may return an object it did not create (another
            /// registration's instance); the scope owns its result only if no one else does.
            /// </summary>
            public bool UserFactory;
        }

        private readonly Container _root;
        internal Entry[] Entries = Array.Empty<Entry>();
        internal int Count;
        private bool _sealed;

        internal ScopeBuilder(Container root) => _root = root;

        internal void Seal() => _sealed = true;

        internal int IndexOf(int typeId)
        {
            var entries = Entries;
            for (int i = 0; i < Count; i++)
                if (entries[i].TypeId == typeId) return i;
            return -1;
        }

        public IScopeBuilder Register<T>(Lifetime lifetime = Lifetime.Scoped) where T : class
            => AddType<T, T>(lifetime);

        public IScopeBuilder Register<TInterface, TImplementation>(Lifetime lifetime = Lifetime.Scoped)
            where TInterface : class
            where TImplementation : class, TInterface
            => AddType<TInterface, TImplementation>(lifetime);

        public IScopeBuilder RegisterFactory<T>(Func<IContainer, T> factory, Lifetime lifetime = Lifetime.Scoped) where T : class
        {
            if (factory == null) throw new ArgumentNullException(nameof(factory));
            // Func is covariant in its result: the user's delegate is the entry's, no wrapper.
            return Add(new Entry
            {
                TypeId = TypeRegistry.GetId<T>(), ServiceType = typeof(T), Lifetime = CheckLifetime(lifetime), Factory = factory,
                TrackDisposal = lifetime == Lifetime.Transient && Container.TracksTransientDisposal(typeof(T)),
                UserFactory = true,
            });
        }

        public IScopeBuilder RegisterInstance<T>(T instance) where T : class
        {
            if (instance == null) throw new ArgumentNullException(nameof(instance));
            return Add(new Entry { TypeId = TypeRegistry.GetId<T>(), ServiceType = typeof(T), Lifetime = Lifetime.Scoped, Instance = instance });
        }

        private IScopeBuilder AddType<TService, TImplementation>(Lifetime lifetime)
            where TService : class
            where TImplementation : class, TService
        {
            // The plan, looked up once per type, also rejects an abstract type or one without a
            // public constructor here rather than at the first resolve.
            var plan = ScopeTypeFactory<TImplementation>.Instance.Plan;
            return Add(new Entry
            {
                TypeId = TypeRegistry.GetId<TService>(), ServiceType = typeof(TService), Lifetime = CheckLifetime(lifetime),
                Factory = ScopeTypeFactory<TImplementation>.Invoke,
                TrackDisposal = lifetime == Lifetime.Transient && plan.TrackTransientDisposal,
            });
        }

        private static Lifetime CheckLifetime(Lifetime lifetime)
        {
            if (lifetime == Lifetime.Singleton)
                throw new ArgumentException("A scope registration lives and dies with its scope: use Lifetime.Scoped (one instance per scope) or Lifetime.Transient.", nameof(lifetime));
            return lifetime;
        }

        private IScopeBuilder Add(Entry entry)
        {
            if (_sealed)
                throw new InvalidOperationException("The scope has been created; its registrations can no longer change.");
            if (_root.IsRegisteredId(entry.TypeId))
                throw new InvalidOperationException(
                    $"'{entry.ServiceType.Name}' is registered on the container; a scope registration may not hide it. Register it on the container as Scoped instead.");

            int existing = IndexOf(entry.TypeId);
            if (existing >= 0) { Entries[existing] = entry; return this; }   // last registration wins, as in ContainerBuilder
            if (Count == Entries.Length) Array.Resize(ref Entries, Math.Max(2, Count * 2));
            Entries[Count++] = entry;
            return this;
        }
    }

    /// <summary>
    /// Builds <typeparamref name="T"/> for scope registrations, through the same constructor the
    /// container would pick (<see cref="Container.ConstructorPlan"/>) or the generated factory
    /// when there is one. One per type per process: reflection for the first few constructions,
    /// then a compiled constructor call, as the container's own tiered factory does (reflection
    /// throughout where the runtime does not compile dynamic code).
    /// </summary>
    internal sealed class ScopeTypeFactory<T> where T : class
    {
        internal static readonly ScopeTypeFactory<T> Instance = new ScopeTypeFactory<T>();
        /// <summary>One delegate instance for every registration of <typeparamref name="T"/>: the construction guard keys on it.</summary>
        internal static readonly Func<IContainer, object> Invoke = Instance.Create;

        private const int CompileAfter = 4;
        private Container.ConstructorPlan _plan;
        private Func<ContainerScope, object> _compiled;
        private int _calls;
        private object[] _args;

        private ScopeTypeFactory() { }

        internal Container.ConstructorPlan Plan
        {
            get
            {
                var plan = Volatile.Read(ref _plan);
                if (plan != null) return plan;
                if (typeof(T).IsAbstract)
                    throw new ArgumentException($"Cannot register abstract type or interface '{typeof(T).Name}'");
                plan = Container.ConstructorPlan.For(typeof(T));
                Volatile.Write(ref _plan, plan);
                return plan;
            }
        }

        private object Create(IContainer container)
        {
            var plan = Plan;
            var direct = DirectFactory<T>.Get();
            object instance = direct != null ? direct(container) : Construct((ContainerScope)container, plan);
            if (plan.HasPostConstruct)
            {
                try { LifecycleProcessor.InvokePostConstruct(instance); }
                catch
                {
                    try { LifecycleProcessor.InvokeDeConstruct(instance); (instance as IDisposable)?.Dispose(); }
                    catch { /* the original failure is the one to report */ }
                    throw;
                }
            }
            return instance;
        }

        private object Construct(ContainerScope scope, Container.ConstructorPlan plan)
        {
            var compiled = Volatile.Read(ref _compiled);
            if (compiled != null) return compiled(scope);
            // A runtime that would only interpret the expression (IL2CPP) stays on reflection:
            // see Container.ConstructorPlan.CompilesCalls.
            if (Container.ConstructorPlan.CompilesCalls && Interlocked.Increment(ref _calls) >= CompileAfter)
            {
                compiled = Compile(plan);
                Volatile.Write(ref _compiled, compiled);
                return compiled(scope);
            }

            var parameters = plan.Parameters;
            if (parameters.Length == 0) return plan.Constructor.Invoke(null);
            // One spare argument array per type, taken out of the field for the call so that a
            // concurrent or re-entered construction uses its own (as the container's TypeFactory
            // does); dropped if the construction throws.
            var args = Interlocked.Exchange(ref _args, null) ?? new object[parameters.Length];
            for (int i = 0; i < args.Length; i++)
                args[i] = scope.ResolveDependency(plan.ParameterTypeIds[i], parameters[i].ParameterType, typeof(T));
            var instance = plan.Constructor.Invoke(args);
            for (int i = 0; i < args.Length; i++) args[i] = null;
            Volatile.Write(ref _args, args);
            return instance;
        }

        private static readonly MethodInfo ResolveDependencyMethod =
            typeof(ContainerScope).GetMethod(nameof(ContainerScope.ResolveDependency), BindingFlags.Instance | BindingFlags.NonPublic);

        private static Func<ContainerScope, object> Compile(Container.ConstructorPlan plan)
        {
            var scope = Expression.Parameter(typeof(ContainerScope), "scope");
            var parameters = plan.Parameters;
            var args = new ParameterExpression[parameters.Length];
            var body = new Expression[parameters.Length + 1];
            for (int i = 0; i < args.Length; i++)
            {
                var type = parameters[i].ParameterType;
                args[i] = Expression.Variable(type);
                body[i] = Expression.Assign(args[i], Expression.Convert(
                    Expression.Call(scope, ResolveDependencyMethod,
                        Expression.Constant(plan.ParameterTypeIds[i]), Expression.Constant(type, typeof(Type)), Expression.Constant(typeof(T), typeof(Type))),
                    type));
            }
            // As the container's compiled call does: the arguments first, then the constructor
            // alone inside the try, its exception wrapped as ConstructorInfo.Invoke wraps it, so
            // a scope type's exceptions look the same before and after its call is compiled.
            var thrown = Expression.Parameter(typeof(Exception), "e");
            body[args.Length] = Expression.TryCatch(
                Expression.Convert(Expression.New(plan.Constructor, args), typeof(object)),
                Expression.Catch(thrown, Expression.Throw(Expression.New(Container.ConstructorPlan.WrapConstructorException, thrown), typeof(object))));
            return Expression.Lambda<Func<ContainerScope, object>>(Expression.Block(typeof(object), args, body), scope).Compile();
        }
    }
}
