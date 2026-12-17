using System;
using System.Collections;
using NUnit.Framework;
using UnityEngine.TestTools;
using StradaPlayerLoop = Strada.Core.Core.PlayerLoop;

namespace Strada.Core.Tests.Tests.Runtime.Services
{
    /// <summary>
    /// M01-10: the Strada PlayerLoop dispatched its callbacks from a live List. A callback
    /// that unregistered itself shifted its successor into its own index, and the loop
    /// moved past it, so that successor (PatternManager.OnUpdate, say) missed the frame.
    /// </summary>
    public sealed class PlayerLoopDispatchTests
    {
        private Action<float> _selfRemoving;
        private Action<float> _middle;
        private Action<float> _last;
        private Action<float> _late;
        private int _middleCalls;
        private int _lastCalls;
        private int _lateCalls;
        private int _selfRemovingCalls;

        [SetUp]
        public void SetUp()
        {
            StradaPlayerLoop.Initialize();
            _middleCalls = _lastCalls = _lateCalls = _selfRemovingCalls = 0;
        }

        [TearDown]
        public void TearDown()
        {
            StradaPlayerLoop.UnregisterUpdate(_selfRemoving);
            StradaPlayerLoop.UnregisterUpdate(_middle);
            StradaPlayerLoop.UnregisterUpdate(_last);
            StradaPlayerLoop.UnregisterUpdate(_late);
            // Leaves no Strada systems installed in Unity's loop for the tests that follow.
            StradaPlayerLoop.Shutdown();
        }

        [UnityTest]
        public IEnumerator CallbackThatUnregistersItself_DoesNotSkipTheNextOne()
        {
            _selfRemoving = _ => { _selfRemovingCalls++; StradaPlayerLoop.UnregisterUpdate(_selfRemoving); };
            _middle = _ => _middleCalls++;
            _last = _ => _lastCalls++;
            StradaPlayerLoop.RegisterUpdate(_selfRemoving);
            StradaPlayerLoop.RegisterUpdate(_middle);
            StradaPlayerLoop.RegisterUpdate(_last);

            yield return null;
            yield return null;
            yield return null;

            Assert.That(_lastCalls, Is.GreaterThan(1), "the Strada update loop did not run");
            Assert.That(_selfRemovingCalls, Is.EqualTo(1), "the callback that unregistered itself kept running");
            Assert.That(_middleCalls, Is.EqualTo(_lastCalls),
                "the callback after one that unregistered itself must still run that frame");
        }

        [UnityTest]
        public IEnumerator CallbackRegisteredDuringDispatch_StartsOnTheNextFrame()
        {
            bool added = false;
            _late = _ => _lateCalls++;
            _middle = _ =>
            {
                _middleCalls++;
                if (added) return;
                added = true;
                StradaPlayerLoop.RegisterUpdate(_late);
            };
            StradaPlayerLoop.RegisterUpdate(_middle);

            yield return null;
            yield return null;
            yield return null;

            Assert.That(_middleCalls, Is.GreaterThan(1), "the Strada update loop did not run");
            Assert.That(_lateCalls, Is.EqualTo(_middleCalls - 1),
                "a callback added during a dispatch must not run in that same dispatch");
        }

        [UnityTest]
        public IEnumerator MethodGroupDelegates_AreDeduplicatedAndUnregisteredByEquality()
        {
            // ECSAdapter and PatternManager register and unregister with a fresh method-group
            // delegate each time; List.Contains/Remove matched those by equality, and the
            // copy-on-write arrays must too.
            var target = new Counter();
            StradaPlayerLoop.RegisterUpdate(target.Tick);
            StradaPlayerLoop.RegisterUpdate(target.Tick);
            _last = _ => _lastCalls++;
            StradaPlayerLoop.RegisterUpdate(_last);

            yield return null;
            yield return null;

            Assert.That(_lastCalls, Is.GreaterThan(0), "the Strada update loop did not run");
            Assert.That(target.Calls, Is.EqualTo(_lastCalls), "an equal delegate registered twice must run once per frame");

            StradaPlayerLoop.UnregisterUpdate(target.Tick);
            int before = target.Calls;
            yield return null;
            yield return null;

            Assert.That(target.Calls, Is.EqualTo(before), "unregistering with an equal delegate must remove the registration");
        }

        private sealed class Counter
        {
            public int Calls;
            public void Tick(float dt) => Calls++;
        }
    }
}
