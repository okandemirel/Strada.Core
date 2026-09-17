using System;
using NUnit.Framework;
using Strada.Core.Patterns;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Patterns
{
    /// <summary>
    /// RT-04: a user OnDispose that throws must not leave the framework-owned resources
    /// (subscription tokens, AddDisposable entries) alive — Dispose cannot be retried once
    /// _disposed is set, so the leak was permanent.
    /// </summary>
    [TestFixture]
    public class BaseDisposeTests
    {
        private sealed class Tracker : IDisposable
        {
            public int Disposed;
            public void Dispose() => Disposed++;
        }

        private sealed class ThrowingController : Controller
        {
            public readonly Tracker Owned = new Tracker();
            public void Acquire() => AddDisposable(Owned);
            protected override void OnDispose() => throw new InvalidOperationException("user hook failed");
        }

        private sealed class ThrowingModel : Model
        {
            public readonly Tracker Owned = new Tracker();
            public void Acquire() => AddDisposable(Owned);
            protected override void OnDispose() => throw new InvalidOperationException("user hook failed");
        }

        [Test]
        public void Controller_OnDisposeThrows_FrameworkResourcesAreStillReleased()
        {
            var controller = new ThrowingController();
            controller.Acquire();
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("user hook failed"));

            Assert.DoesNotThrow(() => controller.Dispose());
            controller.Dispose();

            Assert.That(controller.Owned.Disposed, Is.EqualTo(1));
        }

        [Test]
        public void Model_OnDisposeThrows_FrameworkResourcesAreStillReleased()
        {
            var model = new ThrowingModel();
            model.Acquire();
            LogAssert.Expect(LogType.Exception, new System.Text.RegularExpressions.Regex("user hook failed"));

            Assert.DoesNotThrow(() => model.Dispose());

            Assert.That(model.Owned.Disposed, Is.EqualTo(1));
        }
    }
}
