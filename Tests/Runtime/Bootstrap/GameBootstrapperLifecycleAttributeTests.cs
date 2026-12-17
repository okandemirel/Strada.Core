using System.Collections;
using NUnit.Framework;
using Strada.Core.Bootstrap;
using Strada.Core.DI.Attributes;
using Strada.Core.Modules;
using Strada.Core.Patterns;
using UnityEngine.TestTools;

namespace Strada.Core.Tests.Tests.Runtime.Bootstrap
{
    /// <summary>
    /// M01-06 on the bootstrapper path: a module's service is built by the container but
    /// disposed by the PatternManager (the container hands its ownership over). Its
    /// [PostConstruct] and [DeConstruct] methods must still run, once each.
    /// </summary>
    public partial class GameBootstrapperStateTests
    {
        public sealed class HookedService : Service
        {
            public static int Opens, Closes;
            [PostConstruct] private void Open() => Opens++;
            [DeConstruct] private void Close() => Closes++;
        }

        public class HookedServiceModule : ModuleConfig
        {
            protected override void Configure(IModuleBuilder builder) => builder.RegisterService<HookedService>();
        }

        [UnityTest]
        public IEnumerator AModuleService_HasItsLifecycleHooksRun_OnceEach()
        {
            HookedService.Opens = HookedService.Closes = 0;
            var b = Bootstrap(async: true, Module<HookedServiceModule>(0));
            yield return UntilSettled(b);
            Assert.That(b.State, Is.EqualTo(BootstrapState.Ready));
            Assert.That(HookedService.Opens, Is.EqualTo(1));

            UnityEngine.Object.DestroyImmediate(_go);

            Assert.That(HookedService.Closes, Is.EqualTo(1));
        }
    }
}
