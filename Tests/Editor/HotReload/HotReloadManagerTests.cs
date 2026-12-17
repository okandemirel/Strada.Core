using System;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.Data;
using Strada.Core.Editor.HotReload;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Tests.HotReload
{
    /// <summary>
    /// M09-84: nothing covered HotReloadManager. Its queue is drained only in play mode
    /// (Application.isPlaying), which an edit-mode test cannot enter without a domain reload,
    /// so the reload pass and the exit-play-mode reset are driven through their private
    /// methods, the way other tests here reach private seams. The postprocessor's own
    /// play-mode detection of a saved CD_ asset is still not covered.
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

        private sealed class Throwing : IConfigDependentService
        {
            public void OnConfigReloaded(ConfigData config) => throw new InvalidOperationException("reload failed on purpose");
        }

        private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Static;

        private static HotReloadResult Reload(string path, ConfigData config)
        {
            HotReloadResult result = null;
            Action<HotReloadResult> onComplete = r => result = r;
            HotReloadManager.OnHotReloadComplete += onComplete;
            try
            {
                typeof(HotReloadManager).GetMethod("ProcessConfigChange", Private)
                    .Invoke(null, new object[] { new ConfigChangeInfo { AssetPath = path, Config = config, ConfigType = config.GetType(), Timestamp = DateTime.Now } });
            }
            finally
            {
                HotReloadManager.OnHotReloadComplete -= onComplete;
            }
            Assert.That(result, Is.Not.Null, "a reload pass always reports its result");
            return result;
        }

        private Dependent _a;
        private Throwing _throwing;
        private bool _notifications;
        private Dependent _b;
        private TestConfig _config;

        [SetUp]
        public void SetUp()
        {
            _a = new Dependent();
            _b = new Dependent();
            _throwing = new Throwing();
            // The reload pass logs each result; these tests read the result instead.
            _notifications = HotReloadManager.NotificationsEnabled;
            HotReloadManager.NotificationsEnabled = false;
            _config = ScriptableObject.CreateInstance<TestConfig>();
            _config.name = "CD_HotReloadManagerTests";
        }

        [TearDown]
        public void TearDown()
        {
            // The registry is static: every service any test registered, under either type.
            foreach (var service in new IConfigDependentService[] { _a, _b, _throwing })
            {
                HotReloadManager.UnregisterDependentService<TestConfig>(service);
                HotReloadManager.UnregisterDependentService<OtherConfig>(service);
            }
            HotReloadManager.NotificationsEnabled = _notifications;
            ExitPlayMode();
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

        private static void ExitPlayMode() =>
            typeof(HotReloadManager).GetMethod("OnPlayModeStateChanged", Private)
                .Invoke(null, new object[] { PlayModeStateChange.ExitingPlayMode });

        [Test]
        public void AReload_NotifiesEveryDependentOfThatConfigType_AndRecordsSuccess()
        {
            HotReloadManager.RegisterDependentService<TestConfig>(_a);
            HotReloadManager.RegisterDependentService<OtherConfig>(_b);

            var result = Reload("Assets/CD_HotReloadManagerTests.asset", _config);

            Assert.That(_a.Reloads, Is.EqualTo(1));
            Assert.That(_b.Reloads, Is.EqualTo(0), "a dependent of another config type is not told");
            Assert.That(result.Success, Is.True);
            Assert.That(result.NotifiedServiceCount, Is.EqualTo(1));
            Assert.That(HotReloadManager.LastReloadState.WasSuccessful, Is.True);
            Assert.That(HotReloadManager.LastReloadState.LastConfigPath, Is.EqualTo("Assets/CD_HotReloadManagerTests.asset"));
        }

        [Test]
        public void AReload_WithAThrowingDependent_StillNotifiesTheOthers_AndFails()
        {
            HotReloadManager.RegisterDependentService<TestConfig>(_throwing);
            HotReloadManager.RegisterDependentService<TestConfig>(_a);

            var result = Reload("Assets/CD_HotReloadManagerTests.asset", _config);

            Assert.That(_a.Reloads, Is.EqualTo(1), "one dependent's exception must not skip the next");
            Assert.That(result.Success, Is.False);
            Assert.That(result.Errors, Has.Some.Contains("reload failed on purpose"));
            Assert.That(HotReloadManager.LastReloadState.WasSuccessful, Is.False);
            Assert.That(HotReloadManager.LastReloadState.ErrorMessage, Does.Contain("reload failed on purpose"));
        }

        [Test]
        public void ExitingPlayMode_ClearsThePendingQueueAndTheLastReload()
        {
            Reload("Assets/CD_HotReloadManagerTests.asset", _config);
            Assert.That(HotReloadManager.LastReloadState.HasActivity, Is.True);
            var queue = (System.Collections.Generic.Queue<ConfigChangeInfo>)typeof(HotReloadManager).GetField("_pendingChanges", Private).GetValue(null);
            queue.Enqueue(new ConfigChangeInfo { AssetPath = "Assets/CD_Pending.asset", Config = _config, ConfigType = typeof(TestConfig) });
            Assert.That(HotReloadManager.PendingChangeCount, Is.EqualTo(1));

            ExitPlayMode();

            Assert.That(HotReloadManager.PendingChangeCount, Is.EqualTo(0));
            Assert.That(HotReloadManager.LastReloadState.HasActivity, Is.False, "the last reload belongs to the play session that ended");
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
