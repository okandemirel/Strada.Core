using System;
using System.Threading;

namespace Strada.Core
{
    /// <summary>
    /// Opaque disposable handle for a subscription created by Strada's reactive
    /// primitives (<see cref="Strada.Core.Communication.EventBus"/>,
    /// <see cref="Strada.Core.Sync.ReactiveProperty{T}"/>, etc.).
    /// </summary>
    /// <remarks>
    /// <para>Disposing the token removes <i>exactly</i> the handler it represents —
    /// no other subscribers on the same signal/property are affected.</para>
    /// <para>Disposal is idempotent: a second <see cref="Dispose"/> call is a
    /// no-op, so it is safe to add the token to a <see cref="Strada.Core.Sync.BindingScope"/>
    /// and also keep a local reference.</para>
    /// </remarks>
    public sealed class SubscriptionToken : IDisposable
    {
        private Action _dispose;

        // Two-state form: the disposer is a shared static delegate and the token carries its
        // state itself, so a subscription costs one allocation (this token) instead of two
        // (token + closure). Used by EventBus.Subscribe, the hot subscribe path.
        private object _state1, _state2;
        private Action<object, object> _dispose2;

        internal SubscriptionToken(object state1, object state2, Action<object, object> dispose)
        {
            _state1 = state1; _state2 = state2;
            _dispose2 = dispose ?? throw new ArgumentNullException(nameof(dispose));
        }

        internal SubscriptionToken(Action dispose)
        {
            _dispose = dispose ?? throw new ArgumentNullException(nameof(dispose));
        }

        /// <summary>True until the token has been disposed.</summary>
        public bool IsActive => _dispose != null || _dispose2 != null;

        public void Dispose()
        {
            if (_dispose != null)
            {
                var d = Interlocked.Exchange(ref _dispose, null);
                d?.Invoke();
            }
            if (_dispose2 != null)
            {
                var d2 = Interlocked.Exchange(ref _dispose2, null);
                if (d2 != null)
                {
                    d2(_state1, _state2);
                    _state1 = null; _state2 = null;
                }
            }
        }
    }
}
