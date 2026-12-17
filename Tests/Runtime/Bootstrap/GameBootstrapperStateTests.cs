using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.Modules;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Bootstrap
{
    /// <summary>
    /// DI-07/DI-08: the bootstrapper's one boolean could not tell an interrupted bootstrap
    /// (container and World built, then the object destroyed) from one that never started,
    /// so the interrupted one released nothing; and a system that threw in Initialize was
    /// logged and forgotten while the bootstrap reported a full success.
    /// </summary>
    [TestFixture]
    public partial class GameBootstrapperStateTests
    {
        public sealed class TrackedService : IDisposable
        {
            public static TrackedService Last;
            public bool Disposed;
            public TrackedService() => Last = this;
            public void Dispose() => Disposed = true;
        }

        /// <summary>Registers a disposable service and resolves it during Initialize.</summary>
        public class ServiceModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.Register<TrackedService>();
            public override void Initialize(IServiceLocator services) => services.Get<TrackedService>();
        }

        public class FailingModule : ModuleConfig
        {
            public override void Initialize(IServiceLocator services) => throw new InvalidOperationException("module refused to start");
        }

        /// <summary>Acquires something (a counter stands in for it), then throws.</summary>
        public class ThrowsAfterAcquiringModule : ModuleConfig
        {
            public static int ShutdownCalls;
            public override void Initialize(IServiceLocator services) => throw new InvalidOperationException("threw after acquiring");
            public override void Shutdown() => ShutdownCalls++;
        }

        /// <summary>Re-enters the bootstrapper's Shutdown from its own Shutdown.</summary>
        public class ReentrantShutdownModule : ModuleConfig
        {
            public static GameBootstrapper Target;
            public static int ShutdownCalls;
            public override void Shutdown()
            {
                ShutdownCalls++;
                typeof(GameBootstrapper).GetMethod("Shutdown", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(Target, null);
            }
        }

        /// <summary>Declares a system whose Initialize throws.</summary>
        public class BrokenSystemModule : ModuleConfig
        {
            public void Declare() => _systems.Add(new SystemEntry(typeof(ThrowingSystem)));
        }

        /// <summary>Destroys the bootstrapper from inside Initialize: an interrupted bootstrap.</summary>
        public class SelfDestructModule : ModuleConfig
        {
            public static GameObject Target;
            public override void Initialize(IServiceLocator services) => UnityEngine.Object.Destroy(Target);
        }

        private readonly List<UnityEngine.Object> _cleanup = new List<UnityEngine.Object>();
        private GameObject _go;

        [SetUp]
        public void SetUp()
        {
            TrackedService.Last = null;
            LogAssert.ignoreFailingMessages = true;
        }

        [TearDown]
        public void TearDown()
        {
            LogAssert.ignoreFailingMessages = false;
            if (_go != null) UnityEngine.Object.DestroyImmediate(_go);
            foreach (var o in _cleanup) if (o != null) UnityEngine.Object.DestroyImmediate(o);
            _cleanup.Clear();
        }

        private T Module<T>(int priority) where T : ModuleConfig
        {
            var m = ScriptableObject.CreateInstance<T>();
            typeof(ModuleConfig).GetField("_priority", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(m, priority);
            _cleanup.Add(m);
            return m;
        }

        private GameBootstrapper Bootstrap(bool async, params ModuleConfig[] modules)
        {
            var config = ScriptableObject.CreateInstance<GameBootstrapperConfig>();
            _cleanup.Add(config);
            var entries = new List<ModuleEntry>();
            foreach (var m in modules) entries.Add(new ModuleEntry(m));
            typeof(GameBootstrapperConfig).GetField("_modules", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, entries);
            typeof(GameBootstrapperConfig).GetField("_asyncInitialization", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, async);
            typeof(GameBootstrapperConfig).GetField("_validateOnStart", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(config, false);

            // Inactive while the config is assigned, so Awake sees it.
            _go = new GameObject("bootstrapper");
            _go.SetActive(false);
            var bootstrapper = _go.AddComponent<GameBootstrapper>();
            typeof(GameBootstrapper).GetField("_gameConfig", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(bootstrapper, config);
            _go.SetActive(true);
            return bootstrapper;
        }

        private static IEnumerator UntilSettled(GameBootstrapper b, int maxFrames = 120)
        {
            for (var i = 0; i < maxFrames && b != null && b.State == BootstrapState.Initializing; i++)
                yield return null;
        }

        [UnityTest]
        public IEnumerator CleanBootstrap_IsReady()
        {
            var b = Bootstrap(async: true, Module<ServiceModule>(0));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(b.IsInitialized, Is.True);
            Assert.That(b.InitializedModules, Has.Count.EqualTo(1));
            Assert.That(TrackedService.Last, Is.Not.Null);
            Assert.That(TrackedService.Last.Disposed, Is.False);
        }

        [UnityTest]
        public IEnumerator FailingModule_LeavesTheBootstrapFailed_AndReleasesWhatWasAcquired()
        {
            LogAssert.ignoreFailingMessages = true;
            var b = Bootstrap(async: true, Module<ServiceModule>(0), Module<FailingModule>(1));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Failed));
            Assert.That(b.IsInitialized, Is.False);
            Assert.That(TrackedService.Last, Is.Not.Null, "the first module ran before the second failed");
            Assert.That(TrackedService.Last.Disposed, Is.True, "the container built before the failure must be released");
            Assert.That(GameBootstrapper.Services, Is.Null);
        }

        [UnityTest]
        public IEnumerator DestroyedWhileInitializing_ReleasesWhatWasAcquired()
        {
            var service = Module<ServiceModule>(0);
            var suicide = Module<SelfDestructModule>(1);
            var b = Bootstrap(async: true, service, suicide);
            SelfDestructModule.Target = _go;
            yield return null;
            yield return null;
            yield return null;

            Assert.That(_go == null, Is.True, "the bootstrapper was destroyed mid-initialization");
            Assert.That(TrackedService.Last, Is.Not.Null);
            Assert.That(TrackedService.Last.Disposed, Is.True, "DI-07: an interrupted bootstrap must still release its container");
            Assert.That(GameBootstrapper.Services, Is.Null);
        }

        [UnityTest]
        public IEnumerator AModuleThatThrowsInInitialize_StillHasItsShutdownCalled()
        {
            LogAssert.ignoreFailingMessages = true;
            ThrowsAfterAcquiringModule.ShutdownCalls = 0;
            var b = Bootstrap(async: true, Module<ServiceModule>(0), Module<ThrowsAfterAcquiringModule>(1));
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Failed));
            Assert.That(ThrowsAfterAcquiringModule.ShutdownCalls, Is.EqualTo(1),
                "whatever the module acquired before it threw must get its release call");
        }

        [UnityTest]
        public IEnumerator ShutdownReenteredFromAModule_TearsDownOnce()
        {
            ReentrantShutdownModule.ShutdownCalls = 0;
            var b = Bootstrap(async: true, Module<ServiceModule>(0), Module<ReentrantShutdownModule>(1));
            ReentrantShutdownModule.Target = b;
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            UnityEngine.Object.DestroyImmediate(_go);

            Assert.That(ReentrantShutdownModule.ShutdownCalls, Is.EqualTo(1), "a re-entered Shutdown must not run the module list again");
            Assert.That(TrackedService.Last.Disposed, Is.True);
            Assert.That(GameBootstrapper.Services, Is.Null);
        }

        [UnityTest]
        public IEnumerator ASystemThatFailsToInitialize_LeavesTheBootstrapDegraded()
        {
            LogAssert.ignoreFailingMessages = true;
            var broken = Module<BrokenSystemModule>(0);
            broken.Declare();
            var b = Bootstrap(async: true, broken);
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Degraded));
            Assert.That(b.IsInitialized, Is.True, "degraded still runs");
            Assert.That(b.InitializationFailures, Is.Not.Empty);
        }

        // --- DI-08: system initialization failures are reported, not swallowed -------------------

        public sealed class ThrowingSystem : ISystem
        {
            public void Initialize() => throw new InvalidOperationException("system refused to start");
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        private sealed class FineSystem : ISystem
        {
            public bool Initialized;
            public void Initialize() => Initialized = true;
            public void Update(float deltaTime) { }
            public void Dispose() { }
        }

        [Test]
        public void SystemRunner_RecordsTheSystemsThatFailedToInitialize()
        {
            using var em = new Strada.Core.ECS.Core.EntityManager();
            using var runner = new SystemRunner(em, null, null);
            var fine = new FineSystem();
            LogAssert.ignoreFailingMessages = true;
            runner.AddSystem(new ThrowingSystem(), name: "Broken");
            runner.AddSystem(fine, name: "Fine");

            runner.Initialize();

            Assert.That(runner.InitializationFailures, Is.EqualTo(new[] { "Broken" }));
            Assert.That(fine.Initialized, Is.True, "the failure must stay isolated");
        }
    }
}
