using System;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Strada.Core.ECS;
using Strada.Core.ECS.World;
using Strada.Core.Modules;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Modules
{
    /// <summary>
    /// SystemRunner after the Initialization phase started being ticked (M04-03):
    ///   a system whose Initialize threw was still updated, and adding a system while a phase
    ///   or Initialize was walking its list updated or initialized a system twice.
    /// Plain ISystem implementations count their own calls; SystemBase guards itself.
    /// </summary>
    [TestFixture]
    public class SystemRunnerDispatchTests
    {
        private sealed class Counting : ISystem
        {
            public int Initialized, Updates, Disposed;
            public bool ThrowOnInitialize;
            public Action<Counting> OnInit, OnUpdate;
            public void Initialize()
            {
                Initialized++;
                if (ThrowOnInitialize) throw new InvalidOperationException("system refused to start");
                OnInit?.Invoke(this);
            }
            public void Update(float deltaTime)
            {
                Updates++;
                OnUpdate?.Invoke(this);
            }
            public void Dispose() => Disposed++;
        }

        private Strada.Core.ECS.Core.EntityManager _entities;
        private SystemRunner _runner;

        [SetUp]
        public void SetUp()
        {
            LogAssert.ignoreFailingMessages = true;
            _entities = new Strada.Core.ECS.Core.EntityManager();
            _runner = new SystemRunner(_entities, null, null);
        }

        [TearDown]
        public void TearDown()
        {
            _runner.Dispose();
            _entities.Dispose();
            LogAssert.ignoreFailingMessages = false;
        }

        private static void ExpectInitializeFailures(int count)
        {
            for (int i = 0; i < count; i++)
            {
                LogAssert.Expect(LogType.Error, new Regex("threw during Initialize"));
                LogAssert.Expect(LogType.Exception, new Regex("system refused to start"));
            }
        }

        [Test]
        public void ASystemWhoseInitializeThrew_IsNotTicked_ButIsDisposed()
        {
            ExpectInitializeFailures(2);
            var initPhase = new Counting { ThrowOnInitialize = true };
            var updatePhase = new Counting { ThrowOnInitialize = true };
            _runner.AddSystem(initPhase, UpdatePhase.Initialization);
            _runner.AddSystem(updatePhase, UpdatePhase.Update);

            _runner.Initialize();
            _runner.InitializationUpdate(0.016f);
            _runner.Update(0.016f);

            Assert.That(initPhase.Updates, Is.EqualTo(0));
            Assert.That(updatePhase.Updates, Is.EqualTo(0));
            _runner.Dispose();
            Assert.That(initPhase.Disposed, Is.EqualTo(1));
            Assert.That(updatePhase.Disposed, Is.EqualTo(1));
        }

        [Test]
        public void ALateSystemWhoseInitializeThrew_IsNotTicked()
        {
            ExpectInitializeFailures(1);
            _runner.Initialize();
            var late = new Counting { ThrowOnInitialize = true };
            _runner.AddSystem(late, UpdatePhase.Update);

            _runner.Update(0.016f);

            Assert.That(late.Updates, Is.EqualTo(0));
        }

        [Test]
        public void ASystemAddedDuringAnUpdate_DoesNotMakeAnotherRunTwice()
        {
            var child = new Counting();
            var parent = new Counting();
            parent.OnUpdate = p => { if (p.Updates == 1) _runner.AddSystem(child, UpdatePhase.Initialization, order: -1); };
            _runner.AddSystem(parent, UpdatePhase.Initialization);
            _runner.Initialize();

            _runner.InitializationUpdate(0.016f);
            Assert.That(parent.Updates, Is.EqualTo(1), "the insertion ahead of the parent must not shift it under the loop");

            _runner.InitializationUpdate(0.016f);
            Assert.That(parent.Updates, Is.EqualTo(2));
            Assert.That(child.Updates, Is.EqualTo(1));
            Assert.That(child.Initialized, Is.EqualTo(1));
        }

        [Test]
        public void ASystemAddedToALaterPhaseDuringInitialize_IsInitializedOnce()
        {
            var child = new Counting();
            var parent = new Counting { OnInit = p => { if (p.Initialized == 1) _runner.AddSystem(child, UpdatePhase.Update); } };
            _runner.AddSystem(parent, UpdatePhase.Initialization);

            _runner.Initialize();
            _runner.Update(0.016f);

            Assert.That(child.Initialized, Is.EqualTo(1));
            Assert.That(child.Updates, Is.EqualTo(1));
        }

        [Test]
        public void ASystemAddedToTheSamePhaseDuringInitialize_InitializesEachSystemOnce()
        {
            var child = new Counting();
            var parent = new Counting();
            // Once: on the old code the insertion shifted the parent under the loop, which
            // initialized it again, which inserted again, without end.
            parent.OnInit = p => { if (p.Initialized == 1) _runner.AddSystem(child, UpdatePhase.Update, order: -1); };
            _runner.AddSystem(parent, UpdatePhase.Update);

            _runner.Initialize();
            _runner.Update(0.016f);

            Assert.That(parent.Initialized, Is.EqualTo(1));
            Assert.That(child.Initialized, Is.EqualTo(1));
            Assert.That(parent.Updates, Is.EqualTo(1));
            Assert.That(child.Updates, Is.EqualTo(1));
        }
    }
}
