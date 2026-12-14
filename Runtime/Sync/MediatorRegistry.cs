using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.Patterns;

namespace Strada.Core.Sync
{
    public interface IMediatorRegistry : IDisposable
    {
        TMediator Create<TMediator, TView>(Entity entity, TView view)
            where TMediator : EntityMediator<TView>, new()
            where TView : View;
        void Release<TMediator, TView>(TMediator mediator)
            where TMediator : EntityMediator<TView>, new()
            where TView : View;
        void SyncAll();
        void ReleaseAll();
    }

    public sealed class MediatorRegistry : IMediatorRegistry
    {
        private readonly IContainer _container;
        private readonly List<IMediatorDriver> _activeMediators = new(64);
        // One cursor and one bound per running SyncAll/UpdateAll pass; a SyncAll called from a
        // binding callback runs a nested pass at the next depth, as it did when the registry
        // walked its list directly. The cursor is where that pass is in _activeMediators. A
        // mediator released from inside a pass (its own OnUpdate, a binding callback) is
        // removed from the live list, and every running cursor moves back with it: no pass
        // skips the mediator after it or visits one twice, and none needs a per-frame copy.
        // The bound is one past the last mediator the pass may visit, the membership it
        // started with: a mediator created during the pass (an OnUpdate that releases itself
        // and creates its replacement) waits for the next pass; without it such a pass never
        // ended. The arrays grow only with nesting depth, never per call.
        private int[] _passCursors = new int[4];
        private int[] _passEnds = new int[4];
        private int _passDepth;
        // ReleaseAll's bound, kept like _passEnds.
        private int _releaseEnd;
        private bool _releasing;
        // Set when the registry drives itself from the Strada PlayerLoop; see the constructor.
        private Action<float> _playerLoopDriver;
        private bool _disposed;

        public int ActiveCount => _activeMediators.Count;

        public MediatorRegistry(IContainer container)
        {
            _container = container;
        }

        /// <summary>
        /// Creates a registry that, when <paramref name="autoUpdate"/> is true, runs
        /// <see cref="UpdateAll"/> once per frame from the Strada PlayerLoop (Update phase)
        /// until it is disposed. Nothing ran a mediator's OnUpdate before, and nothing drove a
        /// registry at all: the "auto-sync" a mediator promised was manual (M03-04). Off, the
        /// registry is driven by whoever calls <see cref="SyncAll"/> or <see cref="UpdateAll"/>,
        /// as before. The PlayerLoop runs once <c>PlayerLoop.Initialize()</c> has been called;
        /// GameBootstrapper does that.
        /// </summary>
        public MediatorRegistry(IContainer container, bool autoUpdate) : this(container)
        {
            if (!autoUpdate) return;
            _playerLoopDriver = UpdateAll;
            Strada.Core.Core.PlayerLoop.RegisterUpdate(_playerLoopDriver);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public TMediator Create<TMediator, TView>(Entity entity, TView view)
            where TMediator : EntityMediator<TView>, new()
            where TView : View
        {
            var mediator = MediatorPool<TMediator, TView>.Instance.Rent();
            mediator.Initialize(_container);
            mediator.Bind(entity, view);
            _activeMediators.Add(mediator);
            return mediator;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Release<TMediator, TView>(TMediator mediator)
            where TMediator : EntityMediator<TView>, new()
            where TView : View
        {
            if (mediator == null) return;

            // Only a mediator this registry currently holds active can be released. A second
            // Release used to put the instance on the pool stack a second time, and the next
            // two Create calls handed the same mediator to two callers (RT-08); a mediator
            // that belongs to another registry is not ours to unbind or pool either.
            int index = _activeMediators.IndexOf(mediator);
            if (index < 0) return;

            // Out of the active set before any user code runs, so a Release of the same
            // mediator from its own OnUnbind finds nothing to do.
            RemoveActiveAt(index);
            try
            {
                mediator.Unbind();
            }
            catch
            {
                // The teardown failed: the instance is never pooled, and nothing else holds it
                // any more, so it is disposed here (OnDispose included). The original exception
                // is what the caller sees.
                DisposeDiscarded(mediator);
                throw;
            }

            var driver = (IMediatorDriver)mediator;
            // Not pooled while a teardown is still running further up the stack (this Release
            // came from inside the mediator's own Unbind), after one failed, or once disposed:
            // the next Create would hand that instance out.
            if (driver.CanReturnToPool)
                MediatorPool<TMediator, TView>.Instance.Return(mediator);
            else if (!driver.TeardownInProgress)
                DisposeDiscarded(mediator);   // an earlier direct Unbind failed
        }

        // Disposes a mediator that leaves the registry without going back to the pool. Its
        // exceptions are logged: the caller already has the one that matters.
        private static void DisposeDiscarded(IDisposable mediator)
        {
            try { mediator.Dispose(); }
            catch (Exception ex) { UnityEngine.Debug.LogException(ex); }
        }

        private void RemoveActiveAt(int index)
        {
            _activeMediators.RemoveAt(index);
            if (_releasing && index < _releaseEnd) _releaseEnd--;
            for (int d = 0; d < _passDepth; d++)
            {
                if (index <= _passCursors[d]) _passCursors[d]--;
                if (index < _passEnds[d]) _passEnds[d]--;
            }
        }

        /// <summary>
        /// Syncs the bindings of every active mediator. This used to be an empty body, so any
        /// caller that wired it into an update loop got zero mediators synced instead of N.
        /// </summary>
        public void SyncAll()
        {
            if (_disposed) return;
            RunPass(update: false, 0f);
        }

        /// <summary>
        /// Runs <c>UpdateMediator</c> on every active mediator: syncs its bindings, then calls
        /// its OnUpdate. A registry created with <c>autoUpdate: true</c> calls this every frame.
        /// </summary>
        public void UpdateAll(float deltaTime)
        {
            if (_disposed) return;
            RunPass(update: true, deltaTime);
        }

        private void RunPass(bool update, float deltaTime)
        {
            // A pass started from inside a pass (a binding callback calling SyncAll) syncs every
            // mediator again, so a change it made to one the outer pass already visited is
            // delivered, but it never runs OnUpdate: the outer pass does that once.
            if (_passDepth > 0) update = false;

            int depth = _passDepth;
            if (depth == _passCursors.Length)
            {
                Array.Resize(ref _passCursors, depth * 2);
                Array.Resize(ref _passEnds, depth * 2);
            }
            _passDepth = depth + 1;
            try
            {
                _passEnds[depth] = _activeMediators.Count;
                for (_passCursors[depth] = 0; _passCursors[depth] < _passEnds[depth]; _passCursors[depth]++)
                {
                    var mediator = _activeMediators[_passCursors[depth]];
                    if (update) mediator.UpdateMediator(deltaTime);
                    else mediator.SyncBindings();
                }
            }
            finally
            {
                _passDepth = depth;
            }
        }

        /// <summary>
        /// Disposes every active mediator. Each is taken out of the active set before its
        /// teardown runs, and one that throws does not stop the others (M03-05): the first
        /// exception is rethrown once every mediator has been released, and any later ones are
        /// logged. Mediators released here are disposed, never pooled. A mediator created by a
        /// teardown during this call stays active.
        /// </summary>
        public void ReleaseAll()
        {
            Exception first = null;
            // The mediators active at the start occupy [0, _releaseEnd): a teardown that
            // releases others moves the bound down (RemoveActiveAt), and one it creates is
            // appended past the bound and stays active, so a teardown that always creates a
            // successor cannot keep this loop going. Last first, as before.
            _releaseEnd = _activeMediators.Count;
            _releasing = true;
            try
            {
                while (_releaseEnd > 0)
                {
                    int last = _releaseEnd - 1;
                    var mediator = _activeMediators[last];
                    RemoveActiveAt(last);
                    try { mediator.Dispose(); }
                    catch (Exception ex)
                    {
                        if (first == null) first = ex;
                        else UnityEngine.Debug.LogException(ex);
                    }
                }
            }
            finally
            {
                _releasing = false;
                _releaseEnd = 0;
            }

            if (first != null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(first).Throw();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (_playerLoopDriver != null)
            {
                Strada.Core.Core.PlayerLoop.UnregisterUpdate(_playerLoopDriver);
                _playerLoopDriver = null;
            }
            ReleaseAll();
        }

    }

    internal static class MediatorPool<TMediator, TView>
        where TMediator : EntityMediator<TView>, new()
        where TView : View
    {
        private static MediatorPoolInstance _instance;
        public static MediatorPoolInstance Instance => _instance ??= new MediatorPoolInstance();

        internal sealed class MediatorPoolInstance
        {
            // Cap pool size to prevent unbounded growth if mediators are released
            // faster than they are rented (eg. during teardown of large scenes).
            private const int MaxPoolSize = 256;

            private readonly Stack<TMediator> _available = new(16);
            private readonly object _lock = new();

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public TMediator Rent()
            {
                lock (_lock)
                {
                    return _available.Count > 0 ? _available.Pop() : new TMediator();
                }
            }

            [MethodImpl(MethodImplOptions.AggressiveInlining)]
            public void Return(TMediator mediator)
            {
                lock (_lock)
                {
                    if (_available.Count >= MaxPoolSize) return;  // pool full — drop the instance
                    _available.Push(mediator);
                }
            }
        }
    }
}
