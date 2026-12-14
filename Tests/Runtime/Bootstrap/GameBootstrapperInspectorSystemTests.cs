using System.Collections;
using System.Linq;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.Modules;
using Strada.Core.Sync;
using UnityEngine;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Bootstrap
{
    /// <summary>
    /// M04-05 end to end: a ViewSyncSystem in a module's Systems list is created by the runner,
    /// not the container. It used to run every frame with no registry and the bootstrap said
    /// Ready. Now its [Inject] method is called; with no ViewRegistry registered it fails the
    /// way a throwing Initialize does, and the bootstrap reports Degraded.
    /// </summary>
    public partial class GameBootstrapperStateTests
    {
        public class ViewSyncSystemModule : ModuleConfig
        {
            public void Declare() => _systems.Add(new SystemEntry(typeof(ViewSyncSystem)));
        }

        public class RegistersViewRegistryModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.Register<ViewRegistry>();
        }

        [UnityTest]
        public IEnumerator AnInspectorViewSyncSystem_GetsTheRegisteredViewRegistry()
        {
            var systems = Module<ViewSyncSystemModule>(1);
            systems.Declare();
            var b = Bootstrap(async: true, Module<RegistersViewRegistryModule>(0), systems);
            yield return UntilSettled(b);

            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            var system = GameBootstrapper.Systems.GetAllSystems().OfType<ViewSyncSystem>().Single();
            var registry = typeof(ViewSyncSystem).GetField("_viewRegistry", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(system);
            Assert.That(registry, Is.SameAs(GameBootstrapper.Container.Resolve<ViewRegistry>()));
        }

        [UnityTest]
        public IEnumerator AnInspectorViewSyncSystem_WithNoViewRegistry_IsReportedAsAFailedSystem()
        {
            LogAssert.ignoreFailingMessages = true;
            try
            {
                var systems = Module<ViewSyncSystemModule>(0);
                systems.Declare();
                var b = Bootstrap(async: true, systems);
                yield return UntilSettled(b);

                Assert.That(b.State, Is.EqualTo(BootstrapState.Degraded), "a system with a missing dependency must not pass for a clean start");
                Assert.That(b.InitializationFailures, Has.Count.EqualTo(1));
            }
            finally
            {
                LogAssert.ignoreFailingMessages = false;
            }
        }
    }
}
