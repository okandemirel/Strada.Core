using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.Logging;

namespace Strada.Core.Sync
{
    public sealed class BindingScope : IDisposable
    {
        private readonly List<IDisposable> _disposables = new(8);
        private bool _disposed;

        public T Track<T>(T disposable) where T : IDisposable
        {
            if (disposable is null) throw new ArgumentNullException(nameof(disposable));
            // Registering after teardown used to append to a list nothing walks again, leaving
            // the subscription live and unreachable. Dispose it immediately instead.
            if (_disposed) { disposable.Dispose(); return disposable; }
            TakeOwnership(disposable);
            _disposables.Add(disposable);
            return disposable;
        }

        // Every way into the scope goes through here. An operator the scope holds is the
        // scope's: a binding or computed built on it and disposed early must not take it down
        // with that consumer's chain while the scope is alive.
        private static void TakeOwnership(object disposable)
        {
            if (disposable is IReactiveOperator op) op.TakeOwnership();
        }

        /// <summary>
        /// Adds a disposable (typically a <see cref="Strada.Core.SubscriptionToken"/>) to
        /// the scope so it is disposed in LIFO order when the scope itself is disposed.
        /// Returns the same instance so calls can be chained: <c>scope.Add(bus.Subscribe(...))</c>.
        /// </summary>
        public IDisposable Add(IDisposable disposable)
        {
            if (disposable == null) throw new ArgumentNullException(nameof(disposable));
            if (_disposed) { disposable.Dispose(); return disposable; }
            TakeOwnership(disposable);
            _disposables.Add(disposable);
            return disposable;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Subscribe<T>(IReadOnlyReactiveProperty<T> property, Action<T> handler)
        {
            Add(property.Subscribe(handler));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SubscribeAndInvoke<T>(ReactiveProperty<T> property, Action<T> handler)
        {
            Add(property.SubscribeAndInvoke(handler));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public MappedProperty<TSource, TResult> Select<TSource, TResult>(
            IReadOnlyReactiveProperty<TSource> source,
            Func<TSource, TResult> selector)
        {
            var mapped = source.Select(selector);
            Add(mapped);
            return mapped;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public FilteredProperty<T> Where<T>(
            IReadOnlyReactiveProperty<T> source,
            Func<T, bool> predicate)
        {
            var filtered = source.Where(predicate);
            Add(filtered);
            return filtered;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public CombinedProperty<T1, T2, TResult> CombineLatest<T1, T2, TResult>(
            IReadOnlyReactiveProperty<T1> source1,
            IReadOnlyReactiveProperty<T2> source2,
            Func<T1, T2, TResult> combiner)
        {
            var combined = source1.CombineLatest(source2, combiner);
            Add(combined);
            return combined;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ComputedProperty<T> Computed<T1, T>(
            IReadOnlyReactiveProperty<T1> dep1,
            Func<T1, T> computation)
        {
            var computed = ComputedProperty<T>.From(dep1, computation);
            Add(computed);
            return computed;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public ComputedProperty<T> Computed<T1, T2, T>(
            IReadOnlyReactiveProperty<T1> dep1,
            IReadOnlyReactiveProperty<T2> dep2,
            Func<T1, T2, T> computation)
        {
            var computed = ComputedProperty<T>.From(dep1, dep2, computation);
            Add(computed);
            return computed;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TwoWayBinding<T> BindTwoWay<T>(
            ReactiveProperty<T> source,
            ReactiveProperty<T> target)
        {
            var binding = new TwoWayBinding<T>(source, target);
            Add(binding);
            return binding;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TwoWayBinding<TSource, TTarget> BindTwoWay<TSource, TTarget>(
            ReactiveProperty<TSource> source,
            ReactiveProperty<TTarget> target,
            Func<TSource, TTarget> toTarget,
            Func<TTarget, TSource> toSource)
        {
            var binding = new TwoWayBinding<TSource, TTarget>(source, target, toTarget, toSource);
            Add(binding);
            return binding;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try
            {
                // LIFO disposal so later-acquired tokens release before earlier ones.
                // Each disposal is isolated: _disposed is already true, so one throwing
                // disposable used to abort the loop and leave every earlier entry subscribed
                // forever, with no second chance because Dispose returns early from then on.
                for (int i = _disposables.Count - 1; i >= 0; i--)
                {
                    try
                    {
                        _disposables[i].Dispose();
                    }
                    catch (Exception ex)
                    {
                        StradaLog.LogError(
                            $"BindingScope: a tracked disposable threw during scope teardown: {ex}",
                            LogModule.Sync);
                    }
                }
            }
            finally
            {
                _disposables.Clear();
            }
        }
    }

    public sealed class TwoWayBinding<T> : IDisposable
    {
        private readonly ReactiveProperty<T> _source;
        private readonly ReactiveProperty<T> _target;
        private readonly Action<T> _sourceHandler;
        private readonly Action<T> _targetHandler;
        private Strada.Core.SubscriptionToken _sourceToken;
        private Strada.Core.SubscriptionToken _targetToken;
        private bool _updating;
        private bool _settingUp;
        private bool _sourceChangedDuringSetup;
        private bool _disposed;

        public TwoWayBinding(ReactiveProperty<T> source, ReactiveProperty<T> target)
        {
            _source = source;
            _target = target;
            _sourceHandler = OnSourceChanged;
            _targetHandler = OnTargetChanged;

            // The target is set through its setter, so its subscribers see the initial value
            // (M03-07). The source is observed first, guarded: a target subscriber that
            // normalizes the source (clamps 101 to 100) during that write is only recorded, and
            // the target is written again once the write has finished notifying, so both
            // converge. The target handler is subscribed last, so the initial write cannot echo
            // back. If a target subscriber throws, nothing stays subscribed.
            _settingUp = true;
            _sourceToken = _source.Subscribe(_sourceHandler);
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
            catch { _sourceToken.Dispose(); throw; }
            finally { _settingUp = false; }
            _targetToken = _target.Subscribe(_targetHandler);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(T value)
        {
            if (_settingUp) { _sourceChangedDuringSetup = true; return; }
            if (_updating) return;
            _updating = true;
            try { _target.Value = value; }
            finally { _updating = false; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnTargetChanged(T value)
        {
            if (_updating) return;
            _updating = true;
            try { _source.Value = value; }
            finally { _updating = false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            _targetToken?.Dispose();
        }
    }

    public sealed class TwoWayBinding<TSource, TTarget> : IDisposable
    {
        private readonly ReactiveProperty<TSource> _source;
        private readonly ReactiveProperty<TTarget> _target;
        private readonly Func<TSource, TTarget> _toTarget;
        private readonly Func<TTarget, TSource> _toSource;
        private readonly Action<TSource> _sourceHandler;
        private readonly Action<TTarget> _targetHandler;
        private Strada.Core.SubscriptionToken _sourceToken;
        private Strada.Core.SubscriptionToken _targetToken;
        private bool _updating;
        private bool _settingUp;
        private bool _sourceChangedDuringSetup;
        private bool _disposed;

        public TwoWayBinding(
            ReactiveProperty<TSource> source,
            ReactiveProperty<TTarget> target,
            Func<TSource, TTarget> toTarget,
            Func<TTarget, TSource> toSource)
        {
            _source = source;
            _target = target;
            _toTarget = toTarget;
            _toSource = toSource;
            _sourceHandler = OnSourceChanged;
            _targetHandler = OnTargetChanged;

            // Guarded source first, then the initial value through the setter, then the target
            // handler; see TwoWayBinding<T> (M03-07).
            _settingUp = true;
            _sourceToken = _source.Subscribe(_sourceHandler);
            try
            {
                int passes = 0;
                do
                {
                    if (++passes > ReactiveExtensions.MaxSetupPasses) ReactiveExtensions.ThrowSetupDidNotSettle(GetType());
                    _sourceChangedDuringSetup = false;
                    _target.Value = _toTarget(_source.Value);
                } while (_sourceChangedDuringSetup);
            }
            catch { _sourceToken.Dispose(); throw; }
            finally { _settingUp = false; }
            _targetToken = _target.Subscribe(_targetHandler);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(TSource value)
        {
            if (_settingUp) { _sourceChangedDuringSetup = true; return; }
            if (_updating) return;
            _updating = true;
            try { _target.Value = _toTarget(value); }
            finally { _updating = false; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnTargetChanged(TTarget value)
        {
            if (_updating) return;
            _updating = true;
            try { _source.Value = _toSource(value); }
            finally { _updating = false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            _targetToken?.Dispose();
        }
    }

    public sealed class ValidatedBinding<T> : IDisposable
    {
        private readonly ReactiveProperty<T> _source;
        private readonly ReactiveProperty<T> _target;
        private readonly Func<T, bool> _validator;
        private readonly Action<T> _onInvalid;
        private readonly Action<T> _sourceHandler;
        private readonly Action<T> _targetHandler;
        private Strada.Core.SubscriptionToken _sourceToken;
        private Strada.Core.SubscriptionToken _targetToken;
        private bool _updating;
        private bool _settingUp;
        private bool _sourceChangedDuringSetup;
        private bool _disposed;

        public ValidatedBinding(
            ReactiveProperty<T> source,
            ReactiveProperty<T> target,
            Func<T, bool> validator,
            Action<T> onInvalid = null)
        {
            _source = source;
            _target = target;
            _validator = validator;
            _onInvalid = onInvalid;
            _sourceHandler = OnSourceChanged;
            _targetHandler = OnTargetChanged;

            // Guarded source first, then the initial value through the setter, then the target
            // handler; see TwoWayBinding<T> (M03-07).
            _settingUp = true;
            _sourceToken = _source.Subscribe(_sourceHandler);
            try
            {
                int passes = 0;
                do
                {
                    if (++passes > ReactiveExtensions.MaxSetupPasses) ReactiveExtensions.ThrowSetupDidNotSettle(GetType());
                    _sourceChangedDuringSetup = false;
                    if (_validator(_source.Value))
                        _target.Value = _source.Value;
                } while (_sourceChangedDuringSetup);
            }
            catch { _sourceToken.Dispose(); throw; }
            finally { _settingUp = false; }
            _targetToken = _target.Subscribe(_targetHandler);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnSourceChanged(T value)
        {
            if (_settingUp) { _sourceChangedDuringSetup = true; return; }
            if (_updating) return;
            if (!_validator(value))
            {
                _onInvalid?.Invoke(value);
                return;
            }
            // Assigning Value runs every subscriber of the target synchronously. Without the
            // finally, one throwing subscriber leaves _updating latched true and the binding
            // silently dead for the rest of the session.
            _updating = true;
            try { _target.Value = value; }
            finally { _updating = false; }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void OnTargetChanged(T value)
        {
            if (_updating) return;
            if (!_validator(value))
            {
                _onInvalid?.Invoke(value);
                return;
            }
            _updating = true;
            try { _source.Value = value; }
            finally { _updating = false; }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _sourceToken?.Dispose();
            _targetToken?.Dispose();
        }
    }
}
