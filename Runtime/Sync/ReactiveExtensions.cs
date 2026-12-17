using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;

namespace Strada.Core.Sync
{
    /// <summary>
    /// Marks a reactive property that was produced by an operator rather than owned by the
    /// caller. Operators created through the extension methods below dispose sources carrying
    /// this marker, because a chained intermediate — the <c>Select</c> in
    /// <c>src.Select(f).Where(p)</c> — is unreachable to the caller yet stays subscribed to the
    /// root property forever if nobody disposes it.
    /// </summary>
    internal interface IReactiveOperator : IDisposable
    {
        /// <summary>
        /// Called by a downstream operator that owned this one and is going away. The operator
        /// disposes itself only when nothing subscribes to it any more: an intermediate shared
        /// by two branches (<c>shared = src.Select(f); left = shared.Where(p); right =
        /// shared.Select(g)</c>) used to be disposed by the first branch to go, which silently
        /// froze the other (RT-05). Once released, the LAST remaining subscription to go
        /// completes the disposal — a deferred release used to be forgotten, leaving the
        /// intermediate subscribed to its root forever. An operator the caller built with
        /// <c>new</c> (not <c>OwnedByChain</c>) ignores the call: it is the caller's to dispose.
        /// </summary>
        void ReleaseDownstream();

        /// <summary>
        /// A holder such as a <see cref="BindingScope"/> takes this operator over: it is no
        /// longer owned by the chain, so a downstream consumer that goes away leaves it alone.
        /// </summary>
        void TakeOwnership();
    }

    public static class ReactiveExtensions
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static MappedProperty<TSource, TResult> Select<TSource, TResult>(
            this IReadOnlyReactiveProperty<TSource> source,
            Func<TSource, TResult> selector)
        {
            var op = new MappedProperty<TSource, TResult>(source, selector, ownsSource: true);
            op.OwnedByChain = true;
            return op;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static FilteredProperty<T> Where<T>(
            this IReadOnlyReactiveProperty<T> source,
            Func<T, bool> predicate)
        {
            var op = new FilteredProperty<T>(source, predicate, ownsSource: true);
            op.OwnedByChain = true;
            return op;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static CombinedProperty<T1, T2, TResult> CombineLatest<T1, T2, TResult>(
            this IReadOnlyReactiveProperty<T1> source1,
            IReadOnlyReactiveProperty<T2> source2,
            Func<T1, T2, TResult> combiner)
        {
            var op = new CombinedProperty<T1, T2, TResult>(source1, source2, combiner, ownsSources: true);
            op.OwnedByChain = true;
            return op;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static CombinedProperty<T1, T2, T3, TResult> CombineLatest<T1, T2, T3, TResult>(
            this IReadOnlyReactiveProperty<T1> source1,
            IReadOnlyReactiveProperty<T2> source2,
            IReadOnlyReactiveProperty<T3> source3,
            Func<T1, T2, T3, TResult> combiner)
        {
            var op = new CombinedProperty<T1, T2, T3, TResult>(source1, source2, source3, combiner, ownsSources: true);
            op.OwnedByChain = true;
            return op;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static ThrottledProperty<T> Throttle<T>(
            this IReadOnlyReactiveProperty<T> source,
            float intervalSeconds)
        {
            var op = new ThrottledProperty<T>(source, intervalSeconds, ownsSource: true);
            op.OwnedByChain = true;
            return op;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static DistinctProperty<T> DistinctUntilChanged<T>(
            this IReadOnlyReactiveProperty<T> source)
        {
            var op = new DistinctProperty<T>(source, ownsSource: true);
            op.OwnedByChain = true;
            return op;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IDisposable BindTo<T>(
            this IReadOnlyReactiveProperty<T> source,
            ReactiveProperty<T> target)
        {
            return new PropertyBinding<T>(source, target);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static IDisposable BindTo<TSource, TTarget>(
            this IReadOnlyReactiveProperty<TSource> source,
            ReactiveProperty<TTarget> target,
            Func<TSource, TTarget> converter)
        {
            return new ConvertedBinding<TSource, TTarget>(source, target, converter);
        }

        // A binding's setup writes the target again while target subscribers keep changing the
        // source; a pair that never settles (one flips a bool on every write) used to spin
        // forever. Past this many writes the binding gives up, releases what it subscribed and
        // throws.
        internal const int MaxSetupPasses = 8;

        internal static void ThrowSetupDidNotSettle(Type binding) =>
            throw new InvalidOperationException(
                $"{binding.Name}: the target's subscribers kept changing the source during setup; " +
                $"the values did not settle after {MaxSetupPasses} writes.");

        /// <summary>
        /// Lets go of <paramref name="source"/> if it is an operator this API created: the
        /// source disposes itself once no subscriber remains. A source the caller owns — a
        /// plain ReactiveProperty, or an operator the caller built with <c>new</c>, which is
        /// never marked <c>OwnedByChain</c> — is left alone.
        /// </summary>
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal static void ReleaseIfOperator(object source)
        {
            if (source is IReactiveOperator op)
                op.ReleaseDownstream();
        }
    }

    public sealed class MappedProperty<TSource, TResult>
        : IReadOnlyReactiveProperty<TResult>, IUntypedReactiveProperty, IReactiveOperator, IDisposable
    {
        private readonly IReadOnlyReactiveProperty<TSource> _source;
        private readonly Func<TSource, TResult> _selector;
        private readonly bool _ownsSource;
        private Action<TResult>[] _handlers = Array.Empty<Action<TResult>>();
        private Strada.Core.SubscriptionToken _sourceToken;
        private TResult _cachedValue;
        private bool _disposed;

        public TResult Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _cachedValue;
        }

        public MappedProperty(
            IReadOnlyReactiveProperty<TSource> source,
            Func<TSource, TResult> selector,
            bool ownsSource = false)
        {
            _source = source;
            _selector = selector;
            _ownsSource = ownsSource;
            _cachedValue = _selector(_source.Value);
            _sourceToken = _source.Subscribe(OnSourceChanged);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(TSource value)
        {
            _cachedValue = _selector(value);
            // Iterate the published array, not a live list: a handler that disposes its own
            // token during the callback would otherwise shift the list and skip its successor.
            var snapshot = _handlers;
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i](_cachedValue);
        }

        public Strada.Core.SubscriptionToken Subscribe(Action<TResult> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handlers = ReactiveHandlers.Append(_handlers, handler);
            _subscribers++;
            return new Strada.Core.SubscriptionToken(() =>
            {
                _handlers = ReactiveHandlers.Remove(_handlers, handler);
                if (--_subscribers <= 0 && _released) Dispose();
            });
        }

        /// <inheritdoc />
        public IDisposable SubscribeUntyped(Action onChanged)
        {
            if (onChanged == null) throw new ArgumentNullException(nameof(onChanged));
            return Subscribe(_ => onChanged());
        }

        private int _subscribers;
        private bool _released;
        // Set by the extension methods that build a chain. A caller who wrote `new` owns the
        // operator and is the only one who may dispose it; a downstream release must not.
        internal bool OwnedByChain;

        void IReactiveOperator.TakeOwnership() => OwnedByChain = false;

        /// <summary>One downstream consumer let go of this operator; it goes away with the last one.</summary>
        void IReactiveOperator.ReleaseDownstream()
        {
            if (!OwnedByChain) return;
            _released = true;
            if (_subscribers <= 0) Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            _handlers = Array.Empty<Action<TResult>>();
            if (_ownsSource) ReactiveExtensions.ReleaseIfOperator(_source);
        }
    }

    public sealed class FilteredProperty<T>
        : IReadOnlyReactiveProperty<T>, IUntypedReactiveProperty, IReactiveOperator, IDisposable
    {
        private readonly IReadOnlyReactiveProperty<T> _source;
        private readonly Func<T, bool> _predicate;
        private readonly bool _ownsSource;
        private Action<T>[] _handlers = Array.Empty<Action<T>>();
        private Strada.Core.SubscriptionToken _sourceToken;
        private T _lastValidValue;
        private bool _disposed;

        public T Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _lastValidValue;
        }

        public FilteredProperty(
            IReadOnlyReactiveProperty<T> source,
            Func<T, bool> predicate,
            bool ownsSource = false)
        {
            _source = source;
            _predicate = predicate;
            _ownsSource = ownsSource;
            if (_predicate(_source.Value))
                _lastValidValue = _source.Value;
            _sourceToken = _source.Subscribe(OnSourceChanged);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(T value)
        {
            if (!_predicate(value)) return;
            _lastValidValue = value;
            var snapshot = _handlers;
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i](value);
        }

        public Strada.Core.SubscriptionToken Subscribe(Action<T> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handlers = ReactiveHandlers.Append(_handlers, handler);
            _subscribers++;
            return new Strada.Core.SubscriptionToken(() =>
            {
                _handlers = ReactiveHandlers.Remove(_handlers, handler);
                if (--_subscribers <= 0 && _released) Dispose();
            });
        }

        /// <inheritdoc />
        public IDisposable SubscribeUntyped(Action onChanged)
        {
            if (onChanged == null) throw new ArgumentNullException(nameof(onChanged));
            return Subscribe(_ => onChanged());
        }

        private int _subscribers;
        private bool _released;
        // Set by the extension methods that build a chain. A caller who wrote `new` owns the
        // operator and is the only one who may dispose it; a downstream release must not.
        internal bool OwnedByChain;

        void IReactiveOperator.TakeOwnership() => OwnedByChain = false;

        /// <summary>One downstream consumer let go of this operator; it goes away with the last one.</summary>
        void IReactiveOperator.ReleaseDownstream()
        {
            if (!OwnedByChain) return;
            _released = true;
            if (_subscribers <= 0) Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            _handlers = Array.Empty<Action<T>>();
            if (_ownsSource) ReactiveExtensions.ReleaseIfOperator(_source);
        }
    }

    public sealed class CombinedProperty<T1, T2, TResult>
        : IReadOnlyReactiveProperty<TResult>, IUntypedReactiveProperty, IReactiveOperator, IDisposable
    {
        private readonly IReadOnlyReactiveProperty<T1> _source1;
        private readonly IReadOnlyReactiveProperty<T2> _source2;
        private readonly Func<T1, T2, TResult> _combiner;
        private readonly bool _ownsSources;
        private Action<TResult>[] _handlers = Array.Empty<Action<TResult>>();
        private Strada.Core.SubscriptionToken _source1Token;
        private Strada.Core.SubscriptionToken _source2Token;
        private TResult _cachedValue;
        private bool _disposed;

        public TResult Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _cachedValue;
        }

        public CombinedProperty(
            IReadOnlyReactiveProperty<T1> source1,
            IReadOnlyReactiveProperty<T2> source2,
            Func<T1, T2, TResult> combiner,
            bool ownsSources = false)
        {
            _source1 = source1;
            _source2 = source2;
            _combiner = combiner;
            _ownsSources = ownsSources;
            _cachedValue = _combiner(_source1.Value, _source2.Value);
            _source1Token = _source1.Subscribe(OnSource1Changed);
            _source2Token = _source2.Subscribe(OnSource2Changed);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSource1Changed(T1 _) => UpdateValue();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSource2Changed(T2 _) => UpdateValue();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void UpdateValue()
        {
            _cachedValue = _combiner(_source1.Value, _source2.Value);
            var snapshot = _handlers;
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i](_cachedValue);
        }

        public Strada.Core.SubscriptionToken Subscribe(Action<TResult> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handlers = ReactiveHandlers.Append(_handlers, handler);
            _subscribers++;
            return new Strada.Core.SubscriptionToken(() =>
            {
                _handlers = ReactiveHandlers.Remove(_handlers, handler);
                if (--_subscribers <= 0 && _released) Dispose();
            });
        }

        /// <inheritdoc />
        public IDisposable SubscribeUntyped(Action onChanged)
        {
            if (onChanged == null) throw new ArgumentNullException(nameof(onChanged));
            return Subscribe(_ => onChanged());
        }

        private int _subscribers;
        private bool _released;
        // Set by the extension methods that build a chain. A caller who wrote `new` owns the
        // operator and is the only one who may dispose it; a downstream release must not.
        internal bool OwnedByChain;

        void IReactiveOperator.TakeOwnership() => OwnedByChain = false;

        /// <summary>One downstream consumer let go of this operator; it goes away with the last one.</summary>
        void IReactiveOperator.ReleaseDownstream()
        {
            if (!OwnedByChain) return;
            _released = true;
            if (_subscribers <= 0) Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _source1Token?.Dispose();
            _source2Token?.Dispose();
            _handlers = Array.Empty<Action<TResult>>();
            if (_ownsSources)
            {
                ReactiveExtensions.ReleaseIfOperator(_source1);
                ReactiveExtensions.ReleaseIfOperator(_source2);
            }
        }
    }

    public sealed class CombinedProperty<T1, T2, T3, TResult>
        : IReadOnlyReactiveProperty<TResult>, IUntypedReactiveProperty, IReactiveOperator, IDisposable
    {
        private readonly IReadOnlyReactiveProperty<T1> _source1;
        private readonly IReadOnlyReactiveProperty<T2> _source2;
        private readonly IReadOnlyReactiveProperty<T3> _source3;
        private readonly Func<T1, T2, T3, TResult> _combiner;
        private readonly bool _ownsSources;
        private Action<TResult>[] _handlers = Array.Empty<Action<TResult>>();
        private Strada.Core.SubscriptionToken _source1Token;
        private Strada.Core.SubscriptionToken _source2Token;
        private Strada.Core.SubscriptionToken _source3Token;
        private TResult _cachedValue;
        private bool _disposed;

        public TResult Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _cachedValue;
        }

        public CombinedProperty(
            IReadOnlyReactiveProperty<T1> source1,
            IReadOnlyReactiveProperty<T2> source2,
            IReadOnlyReactiveProperty<T3> source3,
            Func<T1, T2, T3, TResult> combiner,
            bool ownsSources = false)
        {
            _source1 = source1;
            _source2 = source2;
            _source3 = source3;
            _combiner = combiner;
            _ownsSources = ownsSources;
            _cachedValue = _combiner(_source1.Value, _source2.Value, _source3.Value);
            _source1Token = _source1.Subscribe(OnSource1Changed);
            _source2Token = _source2.Subscribe(OnSource2Changed);
            _source3Token = _source3.Subscribe(OnSource3Changed);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSource1Changed(T1 _) => UpdateValue();
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSource2Changed(T2 _) => UpdateValue();
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSource3Changed(T3 _) => UpdateValue();

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void UpdateValue()
        {
            _cachedValue = _combiner(_source1.Value, _source2.Value, _source3.Value);
            var snapshot = _handlers;
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i](_cachedValue);
        }

        public Strada.Core.SubscriptionToken Subscribe(Action<TResult> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handlers = ReactiveHandlers.Append(_handlers, handler);
            _subscribers++;
            return new Strada.Core.SubscriptionToken(() =>
            {
                _handlers = ReactiveHandlers.Remove(_handlers, handler);
                if (--_subscribers <= 0 && _released) Dispose();
            });
        }

        /// <inheritdoc />
        public IDisposable SubscribeUntyped(Action onChanged)
        {
            if (onChanged == null) throw new ArgumentNullException(nameof(onChanged));
            return Subscribe(_ => onChanged());
        }

        private int _subscribers;
        private bool _released;
        // Set by the extension methods that build a chain. A caller who wrote `new` owns the
        // operator and is the only one who may dispose it; a downstream release must not.
        internal bool OwnedByChain;

        void IReactiveOperator.TakeOwnership() => OwnedByChain = false;

        /// <summary>One downstream consumer let go of this operator; it goes away with the last one.</summary>
        void IReactiveOperator.ReleaseDownstream()
        {
            if (!OwnedByChain) return;
            _released = true;
            if (_subscribers <= 0) Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _source1Token?.Dispose();
            _source2Token?.Dispose();
            _source3Token?.Dispose();
            _handlers = Array.Empty<Action<TResult>>();
            if (_ownsSources)
            {
                ReactiveExtensions.ReleaseIfOperator(_source1);
                ReactiveExtensions.ReleaseIfOperator(_source2);
                ReactiveExtensions.ReleaseIfOperator(_source3);
            }
        }
    }

    public sealed class ThrottledProperty<T>
        : IReadOnlyReactiveProperty<T>, IUntypedReactiveProperty, IReactiveOperator, IDisposable
    {
        private readonly IReadOnlyReactiveProperty<T> _source;
        private readonly float _interval;
        private readonly bool _ownsSource;
        // Drains the trailing value once the window closes. Without a pump, a change that
        // arrives inside the window and is followed by silence is stashed in _pendingValue and
        // never emitted — Value keeps reporting the pre-change value forever.
        private readonly Action<float> _drain;
        private Action<T>[] _handlers = Array.Empty<Action<T>>();
        private Strada.Core.SubscriptionToken _sourceToken;
        private T _pendingValue;
        private T _lastEmittedValue;
        private float _lastEmitTime;
        private bool _hasPending;
        private bool _disposed;

        public T Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _lastEmittedValue;
        }

        public ThrottledProperty(
            IReadOnlyReactiveProperty<T> source,
            float intervalSeconds,
            bool ownsSource = false)
        {
            _source = source;
            _interval = intervalSeconds;
            _ownsSource = ownsSource;
            _lastEmittedValue = _source.Value;
            _lastEmitTime = UnityEngine.Time.realtimeSinceStartup;
            _sourceToken = _source.Subscribe(OnSourceChanged);

            _drain = DrainPending;
            Strada.Core.Core.PlayerLoop.RegisterUpdate(_drain);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(T value)
        {
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (now - _lastEmitTime >= _interval)
            {
                _lastEmittedValue = value;
                _lastEmitTime = now;
                _hasPending = false;
                var snapshot = _handlers;
                for (int i = 0; i < snapshot.Length; i++)
                    snapshot[i](value);
            }
            else
            {
                _pendingValue = value;
                _hasPending = true;
            }
        }

        private void DrainPending(float deltaTime)
        {
            if (_disposed || !_hasPending) return;
            if (UnityEngine.Time.realtimeSinceStartup - _lastEmitTime < _interval) return;
            Flush();
        }

        public void Flush()
        {
            if (!_hasPending) return;
            _lastEmittedValue = _pendingValue;
            _lastEmitTime = UnityEngine.Time.realtimeSinceStartup;
            _hasPending = false;
            var snapshot = _handlers;
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i](_lastEmittedValue);
        }

        public Strada.Core.SubscriptionToken Subscribe(Action<T> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handlers = ReactiveHandlers.Append(_handlers, handler);
            _subscribers++;
            return new Strada.Core.SubscriptionToken(() =>
            {
                _handlers = ReactiveHandlers.Remove(_handlers, handler);
                if (--_subscribers <= 0 && _released) Dispose();
            });
        }

        /// <inheritdoc />
        public IDisposable SubscribeUntyped(Action onChanged)
        {
            if (onChanged == null) throw new ArgumentNullException(nameof(onChanged));
            return Subscribe(_ => onChanged());
        }

        private int _subscribers;
        private bool _released;
        // Set by the extension methods that build a chain. A caller who wrote `new` owns the
        // operator and is the only one who may dispose it; a downstream release must not.
        internal bool OwnedByChain;

        void IReactiveOperator.TakeOwnership() => OwnedByChain = false;

        /// <summary>One downstream consumer let go of this operator; it goes away with the last one.</summary>
        void IReactiveOperator.ReleaseDownstream()
        {
            if (!OwnedByChain) return;
            _released = true;
            if (_subscribers <= 0) Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Strada.Core.Core.PlayerLoop.UnregisterUpdate(_drain);
            _sourceToken?.Dispose();
            _handlers = Array.Empty<Action<T>>();
            if (_ownsSource) ReactiveExtensions.ReleaseIfOperator(_source);
        }
    }

    public sealed class DistinctProperty<T>
        : IReadOnlyReactiveProperty<T>, IUntypedReactiveProperty, IReactiveOperator, IDisposable
    {
        private readonly IReadOnlyReactiveProperty<T> _source;
        private readonly EqualityComparer<T> _comparer = EqualityComparer<T>.Default;
        private readonly bool _ownsSource;
        private Action<T>[] _handlers = Array.Empty<Action<T>>();
        private Strada.Core.SubscriptionToken _sourceToken;
        private T _lastValue;
        private bool _disposed;

        public T Value
        {
            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            get => _lastValue;
        }

        public DistinctProperty(IReadOnlyReactiveProperty<T> source, bool ownsSource = false)
        {
            _source = source;
            _ownsSource = ownsSource;
            _lastValue = _source.Value;
            _sourceToken = _source.Subscribe(OnSourceChanged);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(T value)
        {
            if (_comparer.Equals(_lastValue, value)) return;
            _lastValue = value;
            var snapshot = _handlers;
            for (int i = 0; i < snapshot.Length; i++)
                snapshot[i](value);
        }

        public Strada.Core.SubscriptionToken Subscribe(Action<T> handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            _handlers = ReactiveHandlers.Append(_handlers, handler);
            _subscribers++;
            return new Strada.Core.SubscriptionToken(() =>
            {
                _handlers = ReactiveHandlers.Remove(_handlers, handler);
                if (--_subscribers <= 0 && _released) Dispose();
            });
        }

        /// <inheritdoc />
        public IDisposable SubscribeUntyped(Action onChanged)
        {
            if (onChanged == null) throw new ArgumentNullException(nameof(onChanged));
            return Subscribe(_ => onChanged());
        }

        private int _subscribers;
        private bool _released;
        // Set by the extension methods that build a chain. A caller who wrote `new` owns the
        // operator and is the only one who may dispose it; a downstream release must not.
        internal bool OwnedByChain;

        void IReactiveOperator.TakeOwnership() => OwnedByChain = false;

        /// <summary>One downstream consumer let go of this operator; it goes away with the last one.</summary>
        void IReactiveOperator.ReleaseDownstream()
        {
            if (!OwnedByChain) return;
            _released = true;
            if (_subscribers <= 0) Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            _handlers = Array.Empty<Action<T>>();
            if (_ownsSource) ReactiveExtensions.ReleaseIfOperator(_source);
        }
    }

    public sealed class PropertyBinding<T> : IDisposable
    {
        private readonly IReadOnlyReactiveProperty<T> _source;
        private readonly ReactiveProperty<T> _target;
        private Strada.Core.SubscriptionToken _sourceToken;
        private bool _settingUp;
        private bool _sourceChangedDuringSetup;
        private bool _disposed;

        public PropertyBinding(IReadOnlyReactiveProperty<T> source, ReactiveProperty<T> target)
        {
            _source = source;
            _target = target;
            // The target is set through its setter: SetWithoutNotify left the target's
            // subscribers and anything derived from it stale until the source changed again
            // (M03-07). The source is observed first, guarded: a target subscriber that
            // normalizes the source (clamps 101 to 100) during that write is only recorded, and
            // the target is written again once the first write has finished notifying, so every
            // target subscriber ends on the converged value. If a subscriber throws, the binding
            // releases what it subscribed (and a chain operator under it) and rethrows.
            _settingUp = true;
            _sourceToken = _source.Subscribe(OnSourceChanged);
            try
            {
                int passes = 0;
                do
                {
                    if (++passes > ReactiveExtensions.MaxSetupPasses) ReactiveExtensions.ThrowSetupDidNotSettle(GetType());
                    _sourceChangedDuringSetup = false;
                    _target.Value = _source.Value;
                } while (_sourceChangedDuringSetup);
            }
            catch { ReleaseAfterFailedSetup(); throw; }
            finally { _settingUp = false; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(T value)
        {
            if (_settingUp) { _sourceChangedDuringSetup = true; return; }
            _target.Value = value;
        }

        private void ReleaseAfterFailedSetup()
        {
            _disposed = true;
            _sourceToken.Dispose();
            ReactiveExtensions.ReleaseIfOperator(_source);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            // The binding is the terminal consumer of a chain such as hp.Select(f).BindTo(t):
            // nobody else can reach that Select, which stayed subscribed to hp for good, and a
            // Throttle kept its PlayerLoop callback (M03-06). A source the caller owns is left alone.
            ReactiveExtensions.ReleaseIfOperator(_source);
        }
    }

    public sealed class ConvertedBinding<TSource, TTarget> : IDisposable
    {
        private readonly IReadOnlyReactiveProperty<TSource> _source;
        private readonly ReactiveProperty<TTarget> _target;
        private readonly Func<TSource, TTarget> _converter;
        private Strada.Core.SubscriptionToken _sourceToken;
        private bool _settingUp;
        private bool _sourceChangedDuringSetup;
        private bool _disposed;

        public ConvertedBinding(
            IReadOnlyReactiveProperty<TSource> source,
            ReactiveProperty<TTarget> target,
            Func<TSource, TTarget> converter)
        {
            _source = source;
            _target = target;
            _converter = converter;
            // Guarded source first, then the setter, as in PropertyBinding (M03-07).
            _settingUp = true;
            _sourceToken = _source.Subscribe(OnSourceChanged);
            try
            {
                int passes = 0;
                do
                {
                    if (++passes > ReactiveExtensions.MaxSetupPasses) ReactiveExtensions.ThrowSetupDidNotSettle(GetType());
                    _sourceChangedDuringSetup = false;
                    _target.Value = _converter(_source.Value);
                } while (_sourceChangedDuringSetup);
            }
            catch { ReleaseAfterFailedSetup(); throw; }
            finally { _settingUp = false; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(TSource value)
        {
            if (_settingUp) { _sourceChangedDuringSetup = true; return; }
            _target.Value = _converter(value);
        }

        private void ReleaseAfterFailedSetup()
        {
            _disposed = true;
            _sourceToken.Dispose();
            ReactiveExtensions.ReleaseIfOperator(_source);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            // As in PropertyBinding (M03-06).
            ReactiveExtensions.ReleaseIfOperator(_source);
        }
    }
}
