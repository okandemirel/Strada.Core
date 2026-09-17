using NUnit.Framework;
using Strada.Core.Editor.Templates;

namespace Strada.Core.Editor.Tests.Templates
{
    /// <summary>
    /// ED-01: the Assets/Create Controller and Service templates overrode Initialize (not
    /// virtual), Tick (only on TickableController) and Shutdown (does not exist), so the
    /// file they produced never compiled. The generated text must name only the hooks the
    /// framework actually exposes.
    /// </summary>
    [TestFixture]
    public class StradaTemplatesContractTests
    {
        [Test]
        public void ControllerTemplate_UsesTheFrameworkHooks()
        {
            var source = StradaTemplates.GenerateController("Player", "Game.Player");

            Assert.That(source, Does.Contain("class PlayerController : TickableController"));
            Assert.That(source, Does.Contain("protected override void OnInitialize()"));
            Assert.That(source, Does.Contain("public override void Tick(float deltaTime)"));
            Assert.That(source, Does.Contain("protected override void OnDispose()"));
            Assert.That(source, Does.Not.Contain("override void Initialize()"), "Base.Initialize is not virtual");
            Assert.That(source, Does.Not.Contain("Shutdown"), "there is no Shutdown on Controller");
            Assert.That(source, Does.Contain("using Strada.Core.Patterns;"));
        }

        [Test]
        public void ServiceTemplate_UsesTheFrameworkHooks()
        {
            var source = StradaTemplates.GenerateService("Audio", "Game.Audio");

            Assert.That(source, Does.Contain("class AudioService : Service"));
            Assert.That(source, Does.Contain("protected override void OnInitialize()"));
            Assert.That(source, Does.Contain("protected override void OnDispose()"));
            Assert.That(source, Does.Not.Contain("override void Initialize()"));
            Assert.That(source, Does.Not.Contain("Shutdown"));
        }
    }
}
