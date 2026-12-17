using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Strada.Core.Commands;
using UnityEngine;

namespace Strada.Core.Communication
{
    public interface IQuery<TResult> { }

    public interface IQueryHandler<TQuery, TResult> where TQuery : struct, IQuery<TResult>
    {
        TResult Handle(ref TQuery query);
    }

    /// <summary>
    /// Async query marker interface for queries that return results asynchronously.
    /// </summary>
    public interface IAsyncQuery<TResult> { }

    /// <summary>
    /// Async query handler using ValueTask for optimal performance.
    /// </summary>
    public interface IAsyncQueryHandler<TQuery, TResult> where TQuery : struct, IAsyncQuery<TResult>
    {
        ValueTask<TResult> HandleAsync(TQuery query, CancellationToken ct = default);
    }

    /// <summary>
    /// Signal bus for one-to-one command dispatching.
    /// </summary>
    public interface ISignalBus
    {
        void Send<TSignal>(ref TSignal signal) where TSignal : struct;
        void Send<TSignal>(TSignal signal) where TSignal : struct;
        Strada.Core.SubscriptionToken RegisterSignalHandler<TSignal>(Action<TSignal> handler) where TSignal : struct;
        Strada.Core.SubscriptionToken RegisterSignalHandler<TSignal>(ISignalHandler<TSignal> handler) where TSignal : struct;
        bool HasSignalHandler<TSignal>() where TSignal : struct;
        ValueTask SendAsync<TSignal>(TSignal signal, CancellationToken cancellationToken = default) where TSignal : struct;
        Strada.Core.SubscriptionToken RegisterAsyncSignalHandler<TSignal>(IAsyncSignalHandler<TSignal> handler) where TSignal : struct;
        Strada.Core.SubscriptionToken RegisterAsyncSignalHandler<TSignal>(Func<TSignal, CancellationToken, ValueTask> handler) where TSignal : struct;
    }

    /// <summary>
    /// Query bus for request-response patterns.
    /// </summary>
    public interface IQueryBus
    {
        TResult Query<TQuery, TResult>(ref TQuery query) where TQuery : struct, IQuery<TResult>;
        TResult Query<TQuery, TResult>(TQuery query) where TQuery : struct, IQuery<TResult>;
        Strada.Core.SubscriptionToken RegisterQueryHandler<TQuery, TResult>(IQueryHandler<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult>;
        Strada.Core.SubscriptionToken RegisterQueryHandler<TQuery, TResult>(Func<TQuery, TResult> handler) where TQuery : struct, IQuery<TResult>;
        ValueTask<TResult> QueryAsync<TQuery, TResult>(TQuery query, CancellationToken cancellationToken = default) where TQuery : struct, IAsyncQuery<TResult>;
        Strada.Core.SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(IAsyncQueryHandler<TQuery, TResult> handler) where TQuery : struct, IAsyncQuery<TResult>;
        Strada.Core.SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(Func<TQuery, CancellationToken, ValueTask<TResult>> handler) where TQuery : struct, IAsyncQuery<TResult>;
    }

    /// <summary>
    /// Event publisher for one-to-many event broadcasting.
    /// </summary>
    public interface IEventPublisher
    {
        void Publish<TEvent>(ref TEvent message) where TEvent : struct;
        void Publish<TEvent>(TEvent message) where TEvent : struct;
        Strada.Core.SubscriptionToken Subscribe<TEvent>(Action<TEvent> handler) where TEvent : struct;
        int GetSubscriberCount<TEvent>() where TEvent : struct;
    }

    /// <summary>
    /// Unified event bus combining signal, query, and event functionality.
    /// </summary>
    public interface IEventBus : ISignalBus, IQueryBus, IEventPublisher, IDisposable
    {
        void Clear();
    }

    public sealed class EventBus : IEventBus
    {
        private static int _nextSignalTypeId;
        private static int _nextQueryTypeId;
        private static int _nextEventTypeId;
        private static int _nextAsyncSignalTypeId;
        private static int _nextAsyncQueryTypeId;

        private readonly object _lock = new object();

        private object[] _signalHandlers = new object[64];
        private object[] _queryHandlers = new object[64];
        private object[] _eventChannels = new object[64];
        private object[] _asyncSignalHandlers = new object[64];
        private object[] _asyncQueryHandlers = new object[64];

        // Which registration each single-handler slot holds: a bus-wide serial stamped on every
        // registration, written under _lock and read only by token disposal. A token clears its
        // slot only while the slot still holds ITS registration. Comparing the handler instance
        // instead let a stale token remove a later registration of the same handler — after a
        // Clear, or h -> h2 -> h — and the next Send threw "No signal handler registered"
        // (M03-10). Dispatch never reads these.
        private int _registrationSerial;
        private int[] _signalSerials = new int[64];
        private int[] _querySerials = new int[64];
        private int[] _asyncSignalSerials = new int[64];
        private int[] _asyncQuerySerials = new int[64];

        // Written by Dispose on one thread and read by every dispatch on others; without
        // volatile the JIT may hoist the read out of a loop and keep dispatching into a
        // disposed bus. Matches Container._disposed.
        private volatile bool _disposed;

        // Set by editor tooling (the Bus Debugger) to see every message; null in a game.
        private IMessageObserver _observer;

        /// <summary>
        /// An observer told about every event, signal and query this bus dispatches; see
        /// <see cref="IMessageObserver"/>. Null when nothing is watching, which costs one null
        /// check per message.
        /// </summary>
        public IMessageObserver Observer
        {
            get => Volatile.Read(ref _observer);
            set => Volatile.Write(ref _observer, value);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Send<TSignal>(ref TSignal signal) where TSignal : struct
        {
            if (_disposed) ThrowDisposed();

            var id = SignalTypeId<TSignal>.Id;
            var handlers = Volatile.Read(ref _signalHandlers);
            // The slot must be loaded exactly once: a concurrent token disposal or Clear()
            // nulls the element of this very array, so re-reading it after the null test
            // could hand us a null delegate to invoke.
            var handler = id < handlers.Length ? handlers[id] as Action<TSignal> : null;
            var observer = Volatile.Read(ref _observer);
            if (handler != null)
            {
                if (observer == null) { handler(signal); return; }
                // The observer is told even when the handler throws — a failed dispatch is
                // still a dispatch — and an observer that throws must not turn a good dispatch
                // into a failed one, so its call is isolated.
                try { handler(signal); }
                finally { ObserveSignal(observer, typeof(TSignal), signal, true); }
                return;
            }

            if (observer != null) ObserveSignal(observer, typeof(TSignal), signal, false);
            ThrowHandlerNotFoundException<TSignal>("signal");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Send<TSignal>(TSignal signal) where TSignal : struct
        {
            Send(ref signal);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TResult Query<TQuery, TResult>(ref TQuery query) where TQuery : struct, IQuery<TResult>
        {
            if (_disposed) ThrowDisposed();

            var id = QueryTypeId<TQuery>.Id;
            var handlers = Volatile.Read(ref _queryHandlers);
            // Single load of the slot — see Send for why a second read is unsafe.
            var handler = id < handlers.Length ? handlers[id] as IQueryHandler<TQuery, TResult> : null;
            var observer = Volatile.Read(ref _observer);
            if (handler != null)
            {
                if (observer == null)
                    return handler.Handle(ref query);

                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                try { return handler.Handle(ref query); }
                finally { ObserveQuery(observer, typeof(TQuery), query, start, true); }
            }

            if (observer != null) ObserveQuery(observer, typeof(TQuery), query, 0, false);
            ThrowHandlerNotFoundException<TQuery>("query");
            return default;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TResult Query<TQuery, TResult>(TQuery query) where TQuery : struct, IQuery<TResult>
        {
            return Query<TQuery, TResult>(ref query);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Publish<TEvent>(ref TEvent message) where TEvent : struct
        {
            // An observed publish takes its own path, out of line, so this one carries no
            // exception-handling frame. The observer is read without a barrier: IL2CPP compiles
            // every volatile read to a load plus a full fence (dmb ish on ARM64), and the four
            // this path used to take cost the one-subscriber publish its lead over MessagePipe.
            // The observer is editor tooling attached from the main thread; another thread may
            // see a newly attached (or detached) observer late, but a reference read is never torn.
            if (_observer != null)
            {
                PublishObserved(ref message);
                return;
            }

            var id = EventTypeId<TEvent>.Id;
            var channels = Volatile.Read(ref _eventChannels);
            // Slot id holds either null or an EventChannel<TEvent> — ids are unique per event
            // type and Subscribe is the only writer — so the reference is reinterpreted
            // rather than type-checked (castclass) on every publish.
            if (id < channels.Length)
            {
                var channel = Unity.Collections.LowLevel.Unsafe.UnsafeUtility.As<object, EventChannel<TEvent>>(ref channels[id]);
                // A channel means a live bus, so the disposed flag is not read here: Dispose
                // empties every slot (Clear), and Subscribe re-checks the flag under _lock
                // before it fills one.
                if (channel != null)
                {
                    channel.Publish(ref message);
                    return;
                }
            }

            // No channel (an id past the end of the array means nobody ever subscribed to the
            // type here): nothing to deliver, but a disposed bus still refuses the publish.
            if (_disposed) ThrowDisposed();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void PublishObserved<TEvent>(ref TEvent message) where TEvent : struct
        {
            if (_disposed) ThrowDisposed();

            var id = EventTypeId<TEvent>.Id;
            var channels = Volatile.Read(ref _eventChannels);
            // A type without a channel is a channel of no handlers, not a reason to skip the
            // observer: returning early hid those publishes from IMessageObserver while an
            // event whose id happened to fit was reported.
            var channel = id < channels.Length
                ? Unity.Collections.LowLevel.Unsafe.UnsafeUtility.As<object, EventChannel<TEvent>>(ref channels[id])
                : null;
            var observer = Volatile.Read(ref _observer);
            if (observer == null) { channel?.Publish(ref message); return; }

            // The count the observer sees is the one the publish used, taken BEFORE the
            // callbacks: a subscriber that unsubscribes (or subscribes) inside its handler
            // must not change what was reported for this publish.
            int subscribers = channel?.Count ?? 0;
            try { channel?.Publish(ref message); }
            finally { ObserveEvent(observer, typeof(TEvent), message, subscribers); }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Publish<TEvent>(TEvent message) where TEvent : struct
        {
            Publish(ref message);
        }

        /// <summary>
        /// Registers a signal handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes <paramref name="handler"/> from the single-handler slot
        /// for <typeparamref name="TSignal"/>. Disposal is race-safe: once a later
        /// <c>RegisterSignalHandler</c> call (even with the same handler) or a Clear has taken
        /// the slot, the token is inert.
        /// </summary>
        public Strada.Core.SubscriptionToken RegisterSignalHandler<TSignal>(Action<TSignal> handler) where TSignal : struct
        {
            if (_disposed) ThrowDisposed();
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            int serial;
            lock (_lock)
            {
                var id = SignalTypeId<TSignal>.Id;
                EnsureCapacity(ref _signalHandlers, id);
                _signalIdsByType[typeof(TSignal)] = id;
                if (_signalHandlers[id] != null)
                    Debug.LogWarning($"[EventBus] Signal handler for '{typeof(TSignal).Name}' is being replaced.");

                serial = StampSlot(ref _signalSerials, id);
                Volatile.Write(ref _signalHandlers[id], handler);
            }

            return new Strada.Core.SubscriptionToken(() =>
            {
                if (_disposed) return;
                lock (_lock)
                {
                    ClearSlotIfCurrent(_signalHandlers, _signalSerials, SignalTypeId<TSignal>.Id, serial);
                }
            });
        }

        public Strada.Core.SubscriptionToken RegisterSignalHandler<TSignal>(ISignalHandler<TSignal> handler) where TSignal : struct
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return RegisterSignalHandler<TSignal>(handler.Handle);
        }

        public bool HasSignalHandler<TSignal>() where TSignal : struct
        {
            if (_disposed) return false;

            var id = SignalTypeId<TSignal>.Id;
            var handlers = Volatile.Read(ref _signalHandlers);
            return id < handlers.Length && handlers[id] != null;
        }

        /// <summary>
        /// Registers a query handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes <paramref name="handler"/> from the single-handler slot
        /// for <typeparamref name="TQuery"/>. Disposal is race-safe: once a later
        /// <c>RegisterQueryHandler</c> call (even with the same handler) or a Clear has taken
        /// the slot, the token is inert.
        /// </summary>
        public Strada.Core.SubscriptionToken RegisterQueryHandler<TQuery, TResult>(IQueryHandler<TQuery, TResult> handler)
            where TQuery : struct, IQuery<TResult>
        {
            if (_disposed) ThrowDisposed();
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            int serial;
            lock (_lock)
            {
                var id = QueryTypeId<TQuery>.Id;
                EnsureCapacity(ref _queryHandlers, id);
                serial = StampSlot(ref _querySerials, id);
                Volatile.Write(ref _queryHandlers[id], handler);
            }

            return new Strada.Core.SubscriptionToken(() =>
            {
                if (_disposed) return;
                lock (_lock)
                {
                    ClearSlotIfCurrent(_queryHandlers, _querySerials, QueryTypeId<TQuery>.Id, serial);
                }
            });
        }

        /// <summary>
        /// Registers a delegate query handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes it.
        /// </summary>
        /// <remarks>
        /// Note the aliasing difference from the <see cref="IQueryHandler{TQuery,TResult}"/>
        /// overload: <paramref name="handler"/> receives a <i>copy</i> of the query, so writes
        /// to it are not visible to a caller of <c>Query(ref TQuery)</c>, whereas an
        /// <c>IQueryHandler</c> receives the caller's struct by reference and can write through
        /// to it.
        /// </remarks>
        public Strada.Core.SubscriptionToken RegisterQueryHandler<TQuery, TResult>(Func<TQuery, TResult> handler)
            where TQuery : struct, IQuery<TResult>
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            return RegisterQueryHandler(new DelegateQueryHandler<TQuery, TResult>(handler));
        }

        /// <summary>
        /// Subscribes <paramref name="handler"/> to events of type <typeparamref name="TEvent"/>
        /// and returns a <see cref="Strada.Core.SubscriptionToken"/> that, when disposed,
        /// removes exactly this handler.
        /// </summary>
        public Strada.Core.SubscriptionToken Subscribe<TEvent>(Action<TEvent> handler) where TEvent : struct
        {
            if (_disposed) ThrowDisposed();
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            var id = EventTypeId<TEvent>.Id;
            // Fast path: the channel exists, no lock needed to reach it. Only the first
            // subscription of a type takes the bus lock.
            var channels = Volatile.Read(ref _eventChannels);
            var channel = id < channels.Length ? channels[id] as EventChannel<TEvent> : null;

            if (channel == null)
            lock (_lock)
            {
                // Checked again under the lock Dispose sets the flag under: a Subscribe that
                // passed the check above while another thread disposed must not put a channel
                // back into a slot Dispose emptied. Publish's fast path relies on a disposed
                // bus having no channel.
                if (_disposed) ThrowDisposed();
                EnsureCapacity(ref _eventChannels, id);
                channel = _eventChannels[id] as EventChannel<TEvent>;
                if (channel == null)
                {
                    _eventIdsByType[typeof(TEvent)] = id;
                    channel = new EventChannel<TEvent>();
                    // Release store: Publish and GetSubscriberCount read this slot without
                    // taking _lock, so on a weakly ordered CPU (ARM64 — Android/iOS/Switch)
                    // a plain store could publish the reference ahead of the channel's own
                    // field initialisers.
                    Volatile.Write(ref _eventChannels[id], channel);
                }
            }

            channel.Subscribe(handler);
            // The token unsubscribes from the channel it subscribed to, not from whatever
            // channel occupies the slot when it is disposed. After Clear() the slot holds a
            // new channel, and a token from before the Clear used to remove the handler from
            // that new channel — an old scope's cleanup silently killing a new subscription
            // made with the same delegate (RT-07). Unsubscribing from the retired channel is
            // harmless.
            // One allocation: the token carries the channel and the handler and disposes
            // through a shared static delegate, instead of a closure per subscription.
            return new Strada.Core.SubscriptionToken(channel, handler, UnsubscribeFromChannel);
        }

        public int GetSubscriberCount<TEvent>() where TEvent : struct
        {
            if (_disposed) return 0;

            var id = EventTypeId<TEvent>.Id;
            var channels = Volatile.Read(ref _eventChannels);
            if (id >= channels.Length) return 0;

            var channel = channels[id] as EventChannel<TEvent>;
            return channel?.Count ?? 0;
        }

        // Test seam, set through reflection only: runs as Clear begins, before it takes _lock,
        // so a test can hold Dispose at that point and check that a second thread cannot get
        // past Dispose while the slots still hold channels.
        private Action _clearStartingForTests;

        public void Clear()
        {
            _clearStartingForTests?.Invoke();
            lock (_lock)
            {
                Array.Clear(_signalHandlers, 0, _signalHandlers.Length);
                Array.Clear(_queryHandlers, 0, _queryHandlers.Length);
                // Empty each retired channel too. A token issued before the Clear keeps its
                // channel reachable (it unsubscribes from that channel, see Subscribe), and
                // with the handlers left in place that one token kept every other handler on
                // the channel — and whatever they captured — alive as well.
                for (int i = 0; i < _eventChannels.Length; i++)
                    (_eventChannels[i] as IEventChannel)?.Clear();
                Array.Clear(_eventChannels, 0, _eventChannels.Length);
                Array.Clear(_asyncSignalHandlers, 0, _asyncSignalHandlers.Length);
                Array.Clear(_asyncQueryHandlers, 0, _asyncQueryHandlers.Length);
            }
        }

        public void Dispose()
        {
            // The check, the set and the Clear are one critical section (the lock is reentrant,
            // Clear takes it again). With Clear after the lock, a second Dispose could see the
            // flag and return while the slots still held channels, and Publish's fast path,
            // which does not read the flag, would deliver on a disposed bus.
            lock (_lock)
            {
                if (_disposed) return;
                _disposed = true;
                Clear();
            }
        }

        public async ValueTask SendAsync<TSignal>(TSignal signal, CancellationToken cancellationToken = default) where TSignal : struct
        {
            if (_disposed) ThrowDisposed();

            var id = AsyncSignalTypeId<TSignal>.Id;
            var handlers = Volatile.Read(ref _asyncSignalHandlers);
            // Single load of the slot — see Send for why a second read is unsafe.
            var handler = id < handlers.Length
                ? handlers[id] as Func<TSignal, CancellationToken, ValueTask>
                : null;
            var observer = Volatile.Read(ref _observer);
            if (handler != null)
            {
                if (observer == null) { await handler(signal, cancellationToken); return; }
                try { await handler(signal, cancellationToken); }
                finally { ObserveSignal(observer, typeof(TSignal), signal, true); }
                return;
            }

            if (observer != null) ObserveSignal(observer, typeof(TSignal), signal, false);
            ThrowHandlerNotFoundException<TSignal>("async signal");
        }

        /// <summary>
        /// Registers an async signal handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes it from the single-handler slot for <typeparamref name="TSignal"/>.
        /// </summary>
        public Strada.Core.SubscriptionToken RegisterAsyncSignalHandler<TSignal>(IAsyncSignalHandler<TSignal> handler) where TSignal : struct
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            // What lands in the slot is this wrapper, not the caller's handler, so the token
            // has to be built around the local — otherwise its ReferenceEquals guard could
            // never match and the handler could never be unregistered.
            Func<TSignal, CancellationToken, ValueTask> wrapper = (signal, ct) => handler.HandleAsync(signal, ct);
            return RegisterAsyncSignalHandler<TSignal>(wrapper);
        }

        /// <summary>
        /// Registers an async signal handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes <paramref name="handler"/> from the single-handler slot for
        /// <typeparamref name="TSignal"/>. Disposal is race-safe: once a later registration (even
        /// of the same handler) or a Clear has taken the slot, the token is inert.
        /// </summary>
        public Strada.Core.SubscriptionToken RegisterAsyncSignalHandler<TSignal>(Func<TSignal, CancellationToken, ValueTask> handler) where TSignal : struct
        {
            if (_disposed) ThrowDisposed();
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            int serial;
            lock (_lock)
            {
                var id = AsyncSignalTypeId<TSignal>.Id;
                EnsureCapacity(ref _asyncSignalHandlers, id);
                serial = StampSlot(ref _asyncSignalSerials, id);
                Volatile.Write(ref _asyncSignalHandlers[id], handler);
            }

            return new Strada.Core.SubscriptionToken(() =>
            {
                if (_disposed) return;
                lock (_lock)
                {
                    ClearSlotIfCurrent(_asyncSignalHandlers, _asyncSignalSerials, AsyncSignalTypeId<TSignal>.Id, serial);
                }
            });
        }

        public async ValueTask<TResult> QueryAsync<TQuery, TResult>(TQuery query, CancellationToken cancellationToken = default)
            where TQuery : struct, IAsyncQuery<TResult>
        {
            if (_disposed) ThrowDisposed();

            var id = AsyncQueryTypeId<TQuery>.Id;
            var handlers = Volatile.Read(ref _asyncQueryHandlers);
            // Single load of the slot — see Send for why a second read is unsafe.
            var handler = id < handlers.Length
                ? handlers[id] as Func<TQuery, CancellationToken, ValueTask<TResult>>
                : null;
            var observer = Volatile.Read(ref _observer);
            if (handler != null)
            {
                if (observer == null)
                    return await handler(query, cancellationToken);

                long start = System.Diagnostics.Stopwatch.GetTimestamp();
                try { return await handler(query, cancellationToken); }
                finally { ObserveQuery(observer, typeof(TQuery), query, start, true); }
            }

            if (observer != null) ObserveQuery(observer, typeof(TQuery), query, 0, false);
            ThrowHandlerNotFoundException<TQuery>("async query");
            return default;
        }

        /// <summary>
        /// Registers an async query handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes it from the single-handler slot for <typeparamref name="TQuery"/>.
        /// </summary>
        public Strada.Core.SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(IAsyncQueryHandler<TQuery, TResult> handler)
            where TQuery : struct, IAsyncQuery<TResult>
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            // The wrapper, not the caller's handler, is what the token must compare against.
            Func<TQuery, CancellationToken, ValueTask<TResult>> wrapper = (query, ct) => handler.HandleAsync(query, ct);
            return RegisterAsyncQueryHandler<TQuery, TResult>(wrapper);
        }

        /// <summary>
        /// Registers an async query handler and returns a <see cref="Strada.Core.SubscriptionToken"/>
        /// whose disposal removes <paramref name="handler"/> from the single-handler slot for
        /// <typeparamref name="TQuery"/>. Disposal is race-safe: once a later registration (even
        /// of the same handler) or a Clear has taken the slot, the token is inert.
        /// </summary>
        public Strada.Core.SubscriptionToken RegisterAsyncQueryHandler<TQuery, TResult>(Func<TQuery, CancellationToken, ValueTask<TResult>> handler)
            where TQuery : struct, IAsyncQuery<TResult>
        {
            if (_disposed) ThrowDisposed();
            if (handler == null) throw new ArgumentNullException(nameof(handler));

            int serial;
            lock (_lock)
            {
                var id = AsyncQueryTypeId<TQuery>.Id;
                EnsureCapacity(ref _asyncQueryHandlers, id);
                serial = StampSlot(ref _asyncQuerySerials, id);
                Volatile.Write(ref _asyncQueryHandlers[id], handler);
            }

            return new Strada.Core.SubscriptionToken(() =>
            {
                if (_disposed) return;
                lock (_lock)
                {
                    ClearSlotIfCurrent(_asyncQueryHandlers, _asyncQuerySerials, AsyncQueryTypeId<TQuery>.Id, serial);
                }
            });
        }

        // Static type-id allocators. Each unique closed generic T allocates one id per kind.
        // Practically bounded by the number of distinct signal/query/event types in the program,
        // but we still trip an explicit overflow rather than wrapping into negative ids.
        private static int AllocateAndCheck(ref int counter, string kind)
        {
            var id = Interlocked.Increment(ref counter);
            if (id < 0)
                throw new InvalidOperationException(
                    $"EventBus {kind} type-id counter overflowed int.MaxValue.");
            return id;
        }

        private static class SignalTypeId<T>
        {
            public static readonly int Id = AllocateAndCheck(ref _nextSignalTypeId, "signal");
        }

        private static class QueryTypeId<T>
        {
            public static readonly int Id = AllocateAndCheck(ref _nextQueryTypeId, "query");
        }

        private static class EventTypeId<T>
        {
            public static readonly int Id = AllocateAndCheck(ref _nextEventTypeId, "event");
        }

        private static class AsyncSignalTypeId<T>
        {
            public static readonly int Id = AllocateAndCheck(ref _nextAsyncSignalTypeId, "async-signal");
        }

        private static class AsyncQueryTypeId<T>
        {
            public static readonly int Id = AllocateAndCheck(ref _nextAsyncQueryTypeId, "async-query");
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void EnsureCapacity(ref object[] array, int id)
        {
            if (id < array.Length) return;

            var newSize = array.Length;
            while (newSize <= id)
                newSize *= 2;

            var newArray = new object[newSize];
            Array.Copy(array, newArray, array.Length);
            Volatile.Write(ref array, newArray);
        }

        // Under _lock. Stamps slot id with a fresh registration serial and returns it.
        private int StampSlot(ref int[] serials, int id)
        {
            if (id >= serials.Length)
            {
                var newSize = serials.Length;
                while (newSize <= id)
                    newSize *= 2;
                Array.Resize(ref serials, newSize);
            }
            int serial = ++_registrationSerial;
            serials[id] = serial;
            return serial;
        }

        // Under _lock. Empties slot id only if it still holds the registration stamped serial.
        private static void ClearSlotIfCurrent(object[] handlers, int[] serials, int id, int serial)
        {
            if (id < serials.Length && serials[id] == serial && id < handlers.Length)
                Volatile.Write(ref handlers[id], null);
        }

        // The observer is editor tooling. Its failures are logged, never propagated into the
        // game's dispatch; its calls are out of line so the observer-less path stays small.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ObserveSignal(IMessageObserver observer, Type type, object payload, bool handled)
        {
            try { observer.OnSignal(type, payload, handled); }
            catch (Exception e) { Debug.LogException(e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ObserveQuery(IMessageObserver observer, Type type, object payload, long startTimestamp, bool handled)
        {
            double ms = handled ? (System.Diagnostics.Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / System.Diagnostics.Stopwatch.Frequency : 0;
            try { observer.OnQuery(type, payload, ms, handled); }
            catch (Exception e) { Debug.LogException(e); }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ObserveEvent(IMessageObserver observer, Type type, object payload, int subscriberCount)
        {
            try { observer.OnEvent(type, payload, subscriberCount); }
            catch (Exception e) { Debug.LogException(e); }
        }

        /// <summary>Whether a synchronous signal handler is registered for <paramref name="signalType"/> (editor tooling).</summary>
        public bool HasSignalHandler(Type signalType)
        {
            if (signalType == null) return false;
            int id;
            lock (_lock) { if (!_signalIdsByType.TryGetValue(signalType, out id)) return false; }
            var handlers = Volatile.Read(ref _signalHandlers);
            return id < handlers.Length && handlers[id] != null;
        }

        /// <summary>Subscriber count for <paramref name="eventType"/> (editor tooling; 0 when never subscribed).</summary>
        public int GetSubscriberCount(Type eventType)
        {
            if (eventType == null) return 0;
            int id;
            lock (_lock) { if (!_eventIdsByType.TryGetValue(eventType, out id)) return 0; }
            var channels = Volatile.Read(ref _eventChannels);
            return id < channels.Length && channels[id] is IEventChannel channel ? channel.Count : 0;
        }

        /// <summary>Copies the current subscriber delegates of <paramref name="eventType"/> into <paramref name="output"/> (editor tooling).</summary>
        public void GetSubscribers(Type eventType, List<Delegate> output)
        {
            if (eventType == null || output == null) return;
            int id;
            lock (_lock) { if (!_eventIdsByType.TryGetValue(eventType, out id)) return; }
            var channels = Volatile.Read(ref _eventChannels);
            if (id < channels.Length && channels[id] is IEventChannel channel) channel.CopyHandlers(output);
        }

        // Runtime-type lookups for the editor: the generic type-id classes cannot be asked
        // by Type without reflection, so the ids are recorded here at registration.
        private readonly Dictionary<Type, int> _signalIdsByType = new Dictionary<Type, int>();
        private readonly Dictionary<Type, int> _eventIdsByType = new Dictionary<Type, int>();

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowHandlerNotFoundException<T>(string type) =>
            throw new InvalidOperationException($"No {type} handler registered for '{typeof(T).Name}'");

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void ThrowDisposed() =>
            throw new ObjectDisposedException(nameof(EventBus));

        /// <summary>
        /// The disposer every <see cref="Subscribe{TEvent}"/> token shares: the token carries the
        /// channel it subscribed to and the very delegate it added, and disposing it removes
        /// that delegate from that channel (first reference match; see EventChannel.Unsubscribe).
        /// </summary>
        /// <remarks>
        /// One static delegate instead of a closure per subscription keeps a subscribe at one
        /// allocation for the token plus the channel's new handler array. The channel's array is
        /// immutable once published and is replaced by compare-and-swap (see EventChannel).
        /// </remarks>
        private static readonly Action<object, object> UnsubscribeFromChannel =
            (channel, handler) => ((IEventChannel)channel).Unsubscribe((Delegate)handler);

        private interface IEventChannel
        {
            void Clear();
            int Count { get; }
            void CopyHandlers(List<Delegate> output);
            void Unsubscribe(Delegate handler);
        }

        private sealed class EventChannel<T> : IEventChannel
        {
            private const int MaxLoggedFailures = 3;

            // ONE published field: a handler array that is exactly as long as the number of
            // handlers and never holds a null. It is never mutated after publication —
            // subscribe and unsubscribe each build the new array and swap it in with one
            // compare-and-swap — so a publisher that has read the reference walks the set of handlers
            // that existed when its publish began, whatever subscribers do meanwhile. That
            // snapshot is the documented contract (Documentation~/Messaging.md): a handler
            // may dispose its own token, or subscribe another handler, during a publish
            // without changing what that publish delivers.
            //
            // The previous design wrote into a spare slot of the live array and nulled the
            // last handler's slot in place. It allocated nothing on those two paths, but a
            // handler subscribed during a publish could receive the very event that
            // subscribed it, and unsubscribing the last handler cut the walk short. Both
            // paths are cold (wiring, not per-frame); publish, which is not, allocates
            // nothing and no longer tests for a terminator per handler.
            //
            // Writers do not lock. Each builds its new array from the snapshot it read and
            // installs it only if _handlers still holds that snapshot (CompareExchange); a
            // writer that lost the race rebuilds from the newer snapshot. The new array is a
            // pure function of the one it replaces, and published arrays are never reused or
            // mutated, so a lost race can never drop another writer's change. On Editor Mono
            // the two Monitor enter/exit pairs of a subscribe plus unsubscribe measured about
            // 60 ns, two CompareExchange calls about 15 ns.
            private Action<T>[] _handlers = Array.Empty<Action<T>>();
            private int _consecutiveFailures;

            // Up to this length the copies are plain loops. For the 1- and 2-handler arrays
            // of a subscribe/unsubscribe round trip, Array.Copy's argument and type checks
            // measured about 65 ns against about 17 ns for the loops (Editor Mono); 16 is a
            // conservative cut-off, not a measured crossover.
            private const int LoopCopyMax = 16;

            public int Count => Volatile.Read(ref _handlers).Length;

            public void Clear()
            {
                // A writer that read the old array fails its CompareExchange and rebuilds from
                // the empty one, exactly as if it had run after the Clear.
                Interlocked.Exchange(ref _handlers, Array.Empty<Action<T>>());
            }

            public void Unsubscribe(Delegate handler) => Unsubscribe((Action<T>)handler);

            public void CopyHandlers(List<Delegate> output)
            {
                var handlers = Volatile.Read(ref _handlers);
                for (int i = 0; i < handlers.Length; i++)
                    output.Add(handlers[i]);
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Publish(ref T message)
            {
                // This wrapper stays free of exception handling on purpose: RyuJIT refuses to
                // inline any method containing an EH clause regardless of AggressiveInlining,
                // so the try/catch lives in PublishOne and PublishCore, and publishing to a
                // channel with no subscribers costs nothing but one array read.
                var handlers = Volatile.Read(ref _handlers);
                if (handlers.Length == 0) return;

                // One subscriber is the common case by a wide margin, and the array's
                // length IS the handler count, so this is the whole test.
                if (handlers.Length == 1)
                {
                    PublishOne(handlers[0], ref message);
                    return;
                }

                PublishCore(handlers, ref message);
            }

            // Separate from Publish because a method holding a catch clause is never
            // inlined, and Publish has to stay inlineable.
            [MethodImpl(MethodImplOptions.NoInlining)]
            private void PublishOne(Action<T> handler, ref T message)
            {
                try
                {
                    handler(message);
                }
                catch (Exception ex)
                {
                    LogHandlerException(ex);
                    return;
                }

                if (_consecutiveFailures != 0)
                    Volatile.Write(ref _consecutiveFailures, 0);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void PublishCore(Action<T>[] handlers, ref T message)
            {
                bool faulted = false;

                for (int i = 0; i < handlers.Length; i++)
                {
                    try
                    {
                        handlers[i](message);
                    }
                    catch (Exception ex)
                    {
                        faulted = true;
                        LogHandlerException(ex);
                    }
                }

                // A clean publish re-arms the log budget, so an intermittent failure keeps
                // being reported while a permanently broken handler goes quiet.
                if (!faulted && _consecutiveFailures != 0)
                    Volatile.Write(ref _consecutiveFailures, 0);
            }

            [MethodImpl(MethodImplOptions.NoInlining)]
            private void LogHandlerException(Exception ex)
            {
                // Interpolating the exception itself calls Exception.ToString(), which
                // materialises the whole stack trace — hundreds of bytes per publish for a
                // handler that throws every frame. Pay for that once, then log only type and
                // message, then stop.
                var failures = Interlocked.Increment(ref _consecutiveFailures);
                if (failures == 1)
                    Debug.LogError($"[EventBus] Handler for '{typeof(T).Name}' threw: {ex}");
                else if (failures <= MaxLoggedFailures)
                    Debug.LogError($"[EventBus] Handler for '{typeof(T).Name}' threw: {ex.GetType().Name}: {ex.Message}");
                else if (failures == MaxLoggedFailures + 1)
                    Debug.LogError($"[EventBus] Handler for '{typeof(T).Name}' keeps throwing; further exceptions suppressed until a publish succeeds.");
            }

            public void Subscribe(Action<T> handler)
            {
                while (true)
                {
                    // Built whole, then published: a publisher already walking the old array
                    // finishes on the set it started with.
                    var handlers = Volatile.Read(ref _handlers);
                    int count = handlers.Length;
                    var grown = new Action<T>[count + 1];
                    if (count <= LoopCopyMax)
                        for (int i = 0; i < count; i++) grown[i] = handlers[i];
                    else
                        Array.Copy(handlers, grown, count);
                    grown[count] = handler;
                    if (ReferenceEquals(Interlocked.CompareExchange(ref _handlers, grown, handlers), handlers))
                        return;
                }
            }

            public void Unsubscribe(Action<T> handler)
            {
                while (true)
                {
                    var handlers = Volatile.Read(ref _handlers);
                    int count = handlers.Length;

                    // First match, forward, so that removing one of two subscriptions of the
                    // SAME delegate instance leaves the other where it was: a backward scan
                    // removed the later one and silently reordered the survivors.
                    // The token hands back the very delegate it subscribed, so a reference
                    // scan finds it without Delegate.Equals (target + method compare) per slot.
                    int index = -1;
                    for (int i = 0; i < count; i++) { if (ReferenceEquals(handlers[i], handler)) { index = i; break; } }
                    if (index < 0) index = Array.IndexOf(handlers, handler);
                    if (index < 0) return;

                    // Copied, never compacted in place: a walk in progress keeps the array
                    // it started on, so it neither skips nor repeats a handler.
                    Action<T>[] reduced;
                    if (count == 1)
                    {
                        reduced = Array.Empty<Action<T>>();
                    }
                    else
                    {
                        reduced = new Action<T>[count - 1];
                        if (count <= LoopCopyMax)
                        {
                            for (int i = 0; i < index; i++) reduced[i] = handlers[i];
                            for (int i = index + 1; i < count; i++) reduced[i - 1] = handlers[i];
                        }
                        else
                        {
                            Array.Copy(handlers, 0, reduced, 0, index);
                            Array.Copy(handlers, index + 1, reduced, index, count - index - 1);
                        }
                    }

                    if (ReferenceEquals(Interlocked.CompareExchange(ref _handlers, reduced, handlers), handlers))
                        return;
                }
            }
        }

        private sealed class DelegateQueryHandler<TQuery, TResult> : IQueryHandler<TQuery, TResult>
            where TQuery : struct, IQuery<TResult>
        {
            private readonly Func<TQuery, TResult> _handler;

            public DelegateQueryHandler(Func<TQuery, TResult> handler)
            {
                _handler = handler;
            }

            public TResult Handle(ref TQuery query) => _handler(query);
        }
    }
}
