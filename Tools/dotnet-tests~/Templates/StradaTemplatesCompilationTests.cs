using System.Linq;
using NUnit.Framework;
using Strada.Core.DotnetTests.Support;

namespace Strada.Core.DotnetTests.Templates
{
    /// <summary>
    /// ED-01: every Assets/Create template must compile against the framework it targets.
    /// The Controller and Service templates overrode members that do not exist and were
    /// only ever checked by eye. Rendered through the real Editor assembly, compiled here.
    /// </summary>
    [TestFixture]
    public class StradaTemplatesCompilationTests
    {
        [TestCase("System")]
        [TestCase("Controller")]
        [TestCase("Service")]
        [TestCase("Component")]
        [TestCase("View")]
        [TestCase("Config")]
        [TestCase("Command")]
        [TestCase("Event")]
        public void Template_Compiles(string templateType)
        {
            var references = FrameworkReferences.RequireRuntime();
            var source = EditorAssembly.GenerateTemplate(templateType, "Sample", "Game.Sample");
            Assert.That(source, Is.Not.Empty);

            var errors = FrameworkReferences.Compile(new[] { ($"{templateType}.cs", source) }, references);

            if (errors.Count > 0)
                Assert.Fail($"{errors.Count} error(s) in the {templateType} template:\n" +
                            string.Join("\n", errors.Select(e => e.GetMessage())) + "\n\n" + source);
        }
    }
}
