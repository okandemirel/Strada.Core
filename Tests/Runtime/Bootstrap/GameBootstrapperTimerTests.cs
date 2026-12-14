using System;
using System.Collections;
using System.Text.RegularExpressions;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.Communication;
using Strada.Core.DI;
using Strada.Core.ECS;
using Strada.Core.ECS.Core;
using Strada.Core.Modules;
using Strada.Core.Services;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Bootstrap
{
    /// <summary>
    /// M01-04: the TimerService had two owners. The bootstrapper ticks its own instance every
    ///   frame, and TimerService.md told users to tick it too (timers ran at double speed) and to
    ///   register it in a module (the container then served a new instance nobody ticked).
    /// M01-05 (remainder): a container singleton's Dispose may still cancel a timer or destroy
    ///   an entity during teardown.
    /// </summary>
    public partial class GameBootstrapperStateTests
    {
        public class RegistersTimerServiceModule : ModuleConfig
        {
            // TimerService.md, "Registration with DI", before this fix.
            protected override void Configure(IModuleBuilder builder) => builder.RegisterService<TimerService>();
        }

        [UnityTest]
        public IEnumerator AModuleRegisteringTimerService_GetsTheInstanceTheBootstrapperTicks()
        {
            LogAssert.Expect(LogType.Warning, new Regex("TimerService.*framework"));
            var b = Bootstrap(async: true, Module<RegistersTimerServiceModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            var timers = GameBootstrapper.Services.Get<TimerService>();
            bool fired = false;
            timers.After(0.0001f, () => fired = true);
            for (int i = 0; i < 5 && !fired; i++) yield return null;

            Assert.That(fired, Is.True, "the resolved TimerService must be the one the bootstrapper ticks");
        }

        [UnityTest]
        public IEnumerator AnUpdateOnTheFrameworkTimerService_IsIgnored_AndItFiresOncePerFrame()
        {
            var b = Bootstrap(async: true, Module<ServiceModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            var timers = GameBootstrapper.Services.Get<TimerService>();
            int fires = 0;
            timers.Every(0.000001f, () => fires++);
            LogAssert.Expect(LogType.Warning, new Regex("already ticked"));

            // Checkpoints sit after the frame's Update, where the bootstrapper has ticked.
            yield return null;
            int lastFrame = Time.frameCount, lastFires = fires;
            for (int i = 0; i < 6; i++)
            {
                // Before this frame's Update: the bootstrapper has not ticked it yet, so an
                // Update here used to run the timers itself.
                yield return new WaitForFixedUpdate();
                int before = fires;
                // TimerService.md's "Updating Timers", option 1: the user ticks it as well.
                timers.Update(Time.deltaTime);
                Assert.That(fires, Is.EqualTo(before), "an Update on the framework's TimerService adds no firing");

                yield return null;
                int frame = Time.frameCount;
                Assert.That(fires - lastFires, Is.EqualTo(frame - lastFrame),
                    $"one firing per completed frame (frames {lastFrame}..{frame})");
                lastFrame = frame;
                lastFires = fires;
            }
        }

        public sealed class CleansUpThroughTheFramework : IDisposable
        {
            public static bool CleanedUp, HandleWasActive, HandleCancelled, EntityExisted, EntityDestroyed;
            private readonly TimerService _timers;
            private readonly EntityManager _entities;
            private readonly TimerHandle _handle;
            private readonly Entity _entity;

            public CleansUpThroughTheFramework(TimerService timers, EntityManager entities)
            {
                _timers = timers;
                _entities = entities;
                _handle = timers.Every(1f, () => { });
                _entity = entities.CreateEntity();
            }

            public void Dispose()
            {
                // A disposed TimerService reports no active timers and a disposed
                // EntityManager no entities, so these tell a live framework from a dead one.
                HandleWasActive = _handle.IsActive;
                EntityExisted = _entities.Exists(_entity);
                _handle.Cancel();
                _entities.DestroyEntity(_entity);
                HandleCancelled = !_handle.IsActive;
                EntityDestroyed = !_entities.Exists(_entity);
                CleanedUp = true;
            }
        }

        public class CleanupThroughFrameworkModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.Register<CleansUpThroughTheFramework>();
            public override void Initialize(IServiceLocator services) => services.Get<CleansUpThroughTheFramework>();
        }

        [UnityTest]
        public IEnumerator Teardown_LetsASingletonCancelATimerAndDestroyAnEntity()
        {
            CleansUpThroughTheFramework.CleanedUp = CleansUpThroughTheFramework.HandleWasActive =
                CleansUpThroughTheFramework.HandleCancelled = CleansUpThroughTheFramework.EntityExisted =
                CleansUpThroughTheFramework.EntityDestroyed = false;
            var b = Bootstrap(async: true, Module<CleanupThroughFrameworkModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            UnityEngine.Object.DestroyImmediate(_go);

            Assert.That(CleansUpThroughTheFramework.CleanedUp, Is.True,
                "the timer service and the EntityManager must still be alive when container singletons are disposed");
            Assert.That(CleansUpThroughTheFramework.HandleWasActive, Is.True, "the timer was still running at teardown");
            Assert.That(CleansUpThroughTheFramework.EntityExisted, Is.True, "the entity still existed at teardown");
            Assert.That(CleansUpThroughTheFramework.HandleCancelled, Is.True, "the cancel reached a live TimerService");
            Assert.That(CleansUpThroughTheFramework.EntityDestroyed, Is.True, "the destroy reached a live EntityManager");
        }

        // Review round 1, item 7: only the TimerService is reserved. A module's explicit
        // override of another framework key, such as a decorator around the bus, is honoured
        // as it was before.
        public class OverridesTheBusModule : ModuleConfig
        {
            public static int FactoryCalls;
            protected override void Configure(IModuleBuilder builder) =>
                builder.RegisterFactory<IEventBus>(services => { FactoryCalls++; return new EventBus(); });
        }

        [UnityTest]
        public IEnumerator AModuleOverridingIEventBus_IsHonoured()
        {
            OverridesTheBusModule.FactoryCalls = 0;
            var b = Bootstrap(async: true, Module<OverridesTheBusModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));

            var bus = GameBootstrapper.Services.Get<IEventBus>();

            Assert.That(bus, Is.Not.Null);
            Assert.That(OverridesTheBusModule.FactoryCalls, Is.GreaterThanOrEqualTo(1), "the module's factory serves IEventBus");
        }
    }
}
