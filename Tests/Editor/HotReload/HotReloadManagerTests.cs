using System;
using NUnit.Framework;
using Strada.Core.Data;
using Strada.Core.Editor.HotReload;
using UnityEngine;

namespace Strada.Core.Editor.Tests.HotReload
{
    /// <summary>
    /// M09-84: nothing covered HotReloadManager. Its queue and its reload pass run only in
    /// play mode (Application.isPlaying), which an edit-mode test cannot enter without a
    /// domain reload; what edit mode reaches is the dependency registry and the rule that
    /// nothing is queued outside play mode.
    /// </summary>
    [TestFixture]
    public class HotReloadManagerTests
    {
        private sealed class TestConfig : ConfigData { }
        private sealed class OtherConfig : ConfigData { }

        private sealed class Dependent : IConfigDependentService
        {
            public int Reloads;
            public void OnConfigReloaded(ConfigData config) => Reloads++;
        }

        private Dependent _a;
        private Dependent _b;
        private TestConfig _config;

        [SetUp]
        public void SetUp()
        {
            _a = new Dependent();
            _b = new Dependent();
            _config = ScriptableObject.CreateInstance<TestConfig>();
            _config.name = "CD_HotReloadManagerTests";
        }

        [TearDown]
        public void TearDown()
        {
            HotReloadManager.UnregisterDependentService<TestConfig>(_a);
            HotReloadManager.UnregisterDependentService<TestConfig>(_b);
            HotReloadManager.UnregisterDependentService<OtherConfig>(_a);
            UnityEngine.Object.DestroyImmediate(_config);
        }

        [Test]
        public void RegisterDependentService_KeepsEachServiceOncePerConfigType()
        {
            HotReloadManager.RegisterDependentService<TestConfig>(_a);
            HotReloadManager.RegisterDependentService<TestConfig>(_a);
            HotReloadManager.RegisterDependentService<TestConfig>(_b);
            HotReloadManager.RegisterDependentService<OtherConfig>(_a);

            Assert.That(HotReloadManager.GetDependentServices(typeof(TestConfig)), Is.EqualTo(new[] { _a, _b }));
            Assert.That(HotReloadManager.GetDependentServices(typeof(OtherConfig)), Is.EqualTo(new[] { _a }));
            Assert.That(HotReloadManager.GetDependencyMap()[typeof(TestConfig)], Is.EqualTo(2));
        }

        [Test]
        public void UnregisterDependentService_RemovesOnlyThatService()
        {
            HotReloadManager.RegisterDependentService<TestConfig>(_a);
            HotReloadManager.RegisterDependentService<TestConfig>(_b);

            HotReloadManager.UnregisterDependentService<TestConfig>(_a);

            Assert.That(HotReloadManager.GetDependentServices(typeof(TestConfig)), Is.EqualTo(new[] { _b }));
            Assert.That(HotReloadManager.GetDependentServices(typeof(Dependent)), Is.Empty, "an unknown type has no dependents");
        }

        [Test]
        public void OutsidePlayMode_AConfigChangeIsNotQueued()
        {
            Assert.That(Application.isPlaying, Is.False);
            var pending = HotReloadManager.PendingChangeCount;
            var detected = 0;
            Action<ConfigChangeInfo> onDetected = _ => detected++;
            HotReloadManager.OnConfigChangeDetected += onDetected;
            try
            {
                HotReloadManager.QueueConfigChange("Assets/CD_HotReloadManagerTests.asset", _config);
                HotReloadManager.ForceReload(_config);
                HotReloadManager.ForceReload(null);
            }
            finally
            {
                HotReloadManager.OnConfigChangeDetected -= onDetected;
            }

            Assert.That(HotReloadManager.PendingChangeCount, Is.EqualTo(pending), "edit-mode saves must not queue reloads");
            Assert.That(detected, Is.EqualTo(0));
        }
    }
}
