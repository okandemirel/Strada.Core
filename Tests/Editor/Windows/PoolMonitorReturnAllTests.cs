using System.Collections.Generic;
using NUnit.Framework;
using Strada.Core.Editor.Windows;
using Strada.Core.Pooling;
using Strada.Core.Sync;

namespace Strada.Core.Editor.Tests.Windows
{
    /// <summary>
    /// B8 (M05-03): Pool Monitor's "Return All" resolved Clear() first. On an ObjectPool
    /// that discards the idle instances and returns nothing; on a ViewPool it destroys the
    /// whole pool. Only a method that returns active objects may back the button.
    /// </summary>
    [TestFixture]
    public class PoolMonitorReturnAllTests
    {
        [Test]
        public void ViewPool_ReturnsThroughDespawnAll()
        {
            var method = PoolMonitorWindow.FindReturnAllMethod(typeof(ViewPool<>));
            Assert.That(method, Is.Not.Null);
            Assert.That(method.Name, Is.EqualTo("DespawnAll"));
        }

        [Test]
        public void ObjectPool_HasNoReturnAll_SoTheButtonHasNothingToCall()
        {
            // ObjectPool<T> does not track its active instances, so nothing can return
            // them; Clear() would only throw the idle ones away.
            Assert.That(PoolMonitorWindow.FindReturnAllMethod(typeof(ObjectPool<>)), Is.Null);
        }

        [Test]
        public void AListNamedLikeAPool_IsNeverCleared()
        {
            // M05-09: a field such as List<GameObject> _poolPrefabs is picked up by name.
            Assert.That(PoolMonitorWindow.FindReturnAllMethod(typeof(List<int>)), Is.Null);
        }
    }
}
