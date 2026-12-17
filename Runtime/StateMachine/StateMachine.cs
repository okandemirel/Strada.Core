using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Strada.Core.StateMachine
{
    public abstract class StateMachineCore<TState> where TState : class, IState
    {
        protected readonly Dictionary<Type, TState> States = new(8);
        protected readonly Dictionary<Type, List<Transition<TState>>> Transitions = new(8);
        protected readonly List<Transition<TState>> AnyTransitions = new(4);
        protected TState CurrentStateInternal;
        protected Type CurrentStateTypeInternal;
        protected bool IsTransitioningInternal;

        public TState CurrentState => CurrentStateInternal;
        public Type CurrentStateType => CurrentStateTypeInternal;
        public bool IsRunning => CurrentStateInternal != null;

        public event Action<TState, TState> OnStateChanged;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddState<T>(T state) where T : TState
        {
            OnStateAdded(state);
            States[typeof(T)] = state;

            // typeof(T) is the type written at the call site, not the type of the instance. When
            // states are added through a base-typed variable — a factory return, a foreach over a
            // List<TState>, a helper with a base-typed parameter — every registration collapses
            // onto that one key and silently overwrites the previous state, leaving
            // SetState<Concrete>() with nothing to find. Index by the runtime type as well so
            // concrete lookups always resolve.
            if (state != null)
            {
                var runtimeType = state.GetType();
                if (runtimeType != typeof(T))
                    States[runtimeType] = state;
            }
        }

        protected virtual void OnStateAdded(TState state) { }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddTransition<TFrom, TTo>(Func<bool> condition) where TFrom : TState where TTo : TState
        {
            var fromType = typeof(TFrom);
            if (!Transitions.TryGetValue(fromType, out var list))
            {
                list = new List<Transition<TState>>(4);
                Transitions[fromType] = list;
            }

            list.Add(new Transition<TState>(typeof(TTo), condition));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void AddAnyTransition<TTo>(Func<bool> condition) where TTo : TState
        {
            AnyTransitions.Add(new Transition<TState>(typeof(TTo), condition));
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Start<T>() where T : TState
        {
            if (CurrentStateInternal != null) return;
            SetState(typeof(T));
        }

        public void Update(float deltaTime)
        {
            if (CurrentStateInternal == null || IsTransitioningInternal) return;

            CheckTransitions();

            // The guard above ran before the transition pass. CheckTransitions can enter a new
            // state, and OnExit/OnEnter/OnStateChanged are all free to call Stop(), which nulls
            // CurrentStateInternal — dereferencing it again here would throw on the frame a
            // terminal state is entered. IsTransitioningInternal is already cleared by then.
            var state = CurrentStateInternal;
            if (state == null) return;

            state.OnUpdate(deltaTime);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void SetState<T>() where T : TState
        {
            SetState(typeof(T));
        }

        // A Stop or SetState asked for from inside OnExit, OnEnter or OnStateChanged. It runs
        // once the transition in progress has finished, so every listener sees the changes in
        // the order they happened. One slot, last request wins: a callback that asks for two
        // states gets the second, without a queue to allocate. (M04-07: the request used to run
        // nested, so OnExit could re-enter itself without end, listeners heard (B,C) before
        // (A,B), and a nested Stop handed them a null next state.)
        private bool _hasPendingRequest;
        private Type _pendingState; // null with _hasPendingRequest: a pending Stop

        // A chain of requests longer than this is two states sending the machine to each other
        // from their OnEnter; it is cut off with an error instead of hanging the frame.
        private const int MaxChainedRequests = 64;

        public void Stop()
        {
            if (IsTransitioningInternal)
            {
                _hasPendingRequest = true;
                _pendingState = null;
                return;
            }
            Run(null);
        }

        protected void SetState(Type stateType)
        {
            if (IsTransitioningInternal)
            {
                _hasPendingRequest = true;
                _pendingState = stateType;
                return;
            }
            Run(stateType);
        }

        // Performs one request (a state type, or null for Stop) and then the requests its
        // callbacks made, in order.
        private void Run(Type request)
        {
            try
            {
                for (int chained = 0; ; chained++)
                {
                    if (request == null) StopCore();
                    else TransitionCore(request);

                    if (!_hasPendingRequest) return;
                    if (chained == MaxChainedRequests)
                    {
                        Debug.LogError(
                            $"State machine: a state change was re-requested from state callbacks {MaxChainedRequests} times in a row " +
                            $"(last: {(_pendingState != null ? _pendingState.Name : "Stop")}); stopping the chain in {CurrentStateTypeInternal?.Name ?? "<none>"}.");
                        return;
                    }
                    request = _pendingState;
                    _hasPendingRequest = false;
                }
            }
            finally
            {
                // A callback that threw leaves no request behind for the next, unrelated change.
                _hasPendingRequest = false;
                _pendingState = null;
            }
        }

        private void StopCore()
        {
            var state = CurrentStateInternal;
            if (state == null) return;

            // Cleared before OnExit, so a Stop from inside it finds nothing left to stop.
            CurrentStateInternal = null;
            CurrentStateTypeInternal = null;
            IsTransitioningInternal = true;
            try
            {
                state.OnExit();
            }
            finally
            {
                IsTransitioningInternal = false;
            }
        }

        private void TransitionCore(Type stateType)
        {
            if (stateType == CurrentStateTypeInternal) return;
            if (!States.TryGetValue(stateType, out var newState))
            {
                Debug.LogWarning($"Attempted transition to unregistered state: {stateType}");
                return;
            }

            IsTransitioningInternal = true;
            var previousState = CurrentStateInternal;

            try
            {
                previousState?.OnExit();
                CurrentStateInternal = newState;
                CurrentStateTypeInternal = stateType;
                newState.OnEnter();
                OnStateChanged?.Invoke(previousState, newState);
            }
            finally
            {
                IsTransitioningInternal = false;
            }
        }

        private void CheckTransitions()
        {
            foreach (var transition in AnyTransitions)
            {
                // A satisfied any-state transition decides the frame even when its target is
                // already the current state: it holds that state against every transition
                // after it. Skipping it let a lower-priority one fire, and the documented
                // "death always wins" pair flipped Dead and Attack every frame (B6).
                if (Evaluate(transition))
                {
                    if (transition.ToType != CurrentStateTypeInternal)
                        SetState(transition.ToType);
                    return;
                }
            }

            if (CurrentStateTypeInternal != null && Transitions.TryGetValue(CurrentStateTypeInternal, out var stateTransitions))
            {
                foreach (var transition in stateTransitions)
                {
                    if (Evaluate(transition))
                    {
                        SetState(transition.ToType);
                        return;
                    }
                }
            }
        }

        /// <summary>
        /// Evaluates a transition condition, treating a throwing condition as "not taken".
        /// </summary>
        /// <remarks>
        /// Conditions are arbitrary user delegates and nothing above this call wraps them: the
        /// machine is driven directly by caller code, not by PatternManager or the PlayerLoop.
        /// An escaping exception therefore aborted Update before the current state's OnUpdate
        /// ran, so the state machine stalled for as long as the fault persisted.
        /// </remarks>
        private bool Evaluate(in Transition<TState> transition)
        {
            var condition = transition.Condition;
            if (condition == null) return false;

            try
            {
                return condition();
            }
            catch (Exception ex)
            {
                var from = CurrentStateTypeInternal != null ? CurrentStateTypeInternal.Name : "<none>";
                var to = transition.ToType != null ? transition.ToType.Name : "<null>";
                Debug.LogError($"Transition condition {from} -> {to} threw; treating it as false.");
                Debug.LogException(ex);
                return false;
            }
        }
    }

    public sealed class StateMachine<TState> : StateMachineCore<TState> where TState : class, IState
    {
    }

    public sealed class StateMachine<TState, TContext> : StateMachineCore<TState> where TState : class, IState<TContext>
    {
        private readonly TContext _context;

        public TContext Context => _context;

        public StateMachine(TContext context)
        {
            _context = context;
        }

        protected override void OnStateAdded(TState state)
        {
            state.SetContext(_context);
        }
    }

    public readonly struct Transition<TState> where TState : class, IState
    {
        public readonly Type ToType;
        public readonly Func<bool> Condition;

        public Transition(Type toType, Func<bool> condition)
        {
            ToType = toType;
            Condition = condition;
        }
    }
}
