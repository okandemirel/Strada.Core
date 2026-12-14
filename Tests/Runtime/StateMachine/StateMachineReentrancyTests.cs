using System;
using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.StateMachine;

namespace Strada.Core.Tests.Tests.Runtime.StateMachine
{
    /// <summary>
    /// B6: an any-state transition whose target is already the current state did not hold it,
    ///     so the documented "death always wins" setup flipped Dead/Attack every frame.
    /// M04-07: Stop/SetState called from a state callback re-entered the transition: OnExit ran
    ///     without end, listeners saw (B,C) before (A,B), and a nested Stop handed them null.
    /// </summary>
    [TestFixture]
    public sealed class StateMachineReentrancyTests
    {
        private abstract class LoggingState : StateBase
        {
            public static List<string> Log;
            public Action Enter;
            public Action Exit;
            public override void OnEnter() { Log?.Add("enter " + GetType().Name); Enter?.Invoke(); }
            public override void OnExit() { Log?.Add("exit " + GetType().Name); Exit?.Invoke(); }
        }

        private sealed class A : LoggingState { }
        private sealed class B : LoggingState { }
        private sealed class C : LoggingState { }
        private sealed class Dead : LoggingState { }
        private sealed class Attack : LoggingState { }

        [SetUp]
        public void SetUp() => LoggingState.Log = new List<string>();

        [TearDown]
        public void TearDown() => LoggingState.Log = null;

        [Test]
        public void AnyTransition_ToTheCurrentState_HoldsIt_AgainstLowerPriorityTransitions()
        {
            var sm = new StateMachine<StateBase>();
            sm.AddState(new A());
            sm.AddState(new Dead());
            sm.AddState(new Attack());
            bool dead = true, attacking = true;
            // The documented order: death first, then attack.
            sm.AddAnyTransition<Dead>(() => dead);
            sm.AddAnyTransition<Attack>(() => attacking);
            sm.Start<A>();

            var seen = new List<Type>();
            for (int frame = 0; frame < 4; frame++)
            {
                sm.Update(0.016f);
                seen.Add(sm.CurrentStateType);
            }

            Assert.That(seen, Is.All.EqualTo(typeof(Dead)), "death always wins; it must not alternate with Attack");
        }

        [Test]
        public void Stop_CalledFromOnExit_ExitsOnce()
        {
            var sm = new StateMachine<StateBase>();
            var a = new A();
            sm.AddState(a);
            sm.Start<A>();
            int exits = 0;
            a.Exit = () => { if (++exits > 3) Assert.Fail("OnExit re-entered"); sm.Stop(); };

            sm.Stop();

            Assert.That(exits, Is.EqualTo(1));
            Assert.That(sm.IsRunning, Is.False);
        }

        [Test]
        public void SetState_CalledFromOnExit_DuringStop_ExitsOnce()
        {
            var sm = new StateMachine<StateBase>();
            var a = new A();
            sm.AddState(a);
            sm.AddState(new B());
            sm.Start<A>();
            int exits = 0;
            a.Exit = () => { if (++exits > 3) Assert.Fail("OnExit re-entered"); sm.SetState<B>(); };

            sm.Stop();

            Assert.That(exits, Is.EqualTo(1));
        }

        [Test]
        public void SetState_CalledFromOnEnter_ReportsEachTransitionInOrder()
        {
            var sm = new StateMachine<StateBase>();
            var a = new A();
            var b = new B();
            var c = new C();
            sm.AddState(a);
            sm.AddState(b);
            sm.AddState(c);
            sm.Start<A>();
            b.Enter = () => sm.SetState<C>();

            var events = new List<(IState, IState)>();
            sm.OnStateChanged += (prev, next) => events.Add((prev, next));

            sm.SetState<B>();

            Assert.That(events, Is.EqualTo(new List<(IState, IState)> { (a, b), (b, c) }));
            Assert.That(LoggingState.Log, Is.EqualTo(new[] { "enter A", "exit A", "enter B", "exit B", "enter C" }));
            Assert.That(sm.CurrentState, Is.SameAs(c));
        }

        [Test]
        public void Stop_CalledFromOnEnter_NeverHandsListenersANullNextState()
        {
            var sm = new StateMachine<StateBase>();
            var a = new A();
            var b = new B();
            sm.AddState(a);
            sm.AddState(b);
            sm.Start<A>();
            b.Enter = () => sm.Stop();

            var events = new List<(IState, IState)>();
            // The listener Documentation~/StateMachine.md shows: next.GetType() on every change.
            sm.OnStateChanged += (prev, next) => { events.Add((prev, next)); _ = next.GetType(); };

            Assert.DoesNotThrow(() => sm.SetState<B>());

            Assert.That(events, Is.EqualTo(new List<(IState, IState)> { (a, b) }));
            Assert.That(sm.IsRunning, Is.False);
            Assert.That(LoggingState.Log, Is.EqualTo(new[] { "enter A", "exit A", "enter B", "exit B" }));
        }

        [Test]
        public void StatesThatBounceForever_AreCutOff_InsteadOfHanging()
        {
            var sm = new StateMachine<StateBase>();
            var a = new A();
            var b = new B();
            sm.AddState(a);
            sm.AddState(b);
            sm.Start<A>();
            a.Enter = () => sm.SetState<B>();
            b.Enter = () => sm.SetState<A>();

            UnityEngine.TestTools.LogAssert.Expect(UnityEngine.LogType.Error,
                new System.Text.RegularExpressions.Regex("re-requested"));
            sm.SetState<B>();

            Assert.That(sm.IsRunning, Is.True);
        }
    }
}
