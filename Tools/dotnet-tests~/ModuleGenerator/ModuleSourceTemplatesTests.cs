using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using NUnit.Framework;
using Strada.Core.DotnetTests.Support;
using Strada.Core.Editor.ModuleGenerator.Config;
using Strada.Core.Editor.ModuleGenerator.Templates;

namespace Strada.Core.DotnetTests.ModuleGenerator
{
    /// <summary>
    /// ED-01/ED-02/ED-03: every supported component selection must produce files that
    /// compile against the real framework, and the module config must register exactly
    /// the types the selection generates.
    /// </summary>
    [TestFixture]
    public class ModuleSourceTemplatesTests
    {
        const string Name = "Inventory";
        const string Ns = "Game.Modules.Inventory";

        // Every selection the generator's UI can produce that is valid (validation rejects
        // ConfigData-without-ValueObject and Mediator-without-View as errors).
        public static IEnumerable<TestCaseData> Selections()
        {
            yield return Case("default", new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true, controller: true, configData: true, valueObject: true));
            yield return Case("no-interface", new ModuleTemplateOptions(moduleConfig: true, service: true, controller: true));
            yield return Case("no-service", new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, controller: true));
            yield return Case("no-controller", new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true));
            yield return Case("service-only", new ModuleTemplateOptions(service: true));
            yield return Case("controller-only", new ModuleTemplateOptions(moduleConfig: true, controller: true));
            yield return Case("config-only", new ModuleTemplateOptions(moduleConfig: true));
            yield return Case("mvcs-full", new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true, controller: true, model: true, view: true));
            yield return Case("ecs", new ModuleTemplateOptions(ecsSystem: true, ecsComponent: true, view: true, entityMediator: true));
            yield return Case("data", new ModuleTemplateOptions(configData: true, valueObject: true, events: true, signals: true));
            yield return Case("everything-but-tests", new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true, controller: true, model: true, view: true, ecsSystem: true, ecsComponent: true, entityMediator: true, configData: true, valueObject: true, events: true, signals: true));
            yield return Case("no-summaries", new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true, controller: true, summaries: false));
            // The Test module type's defaults; the files reference NUnit and UnityEditor.
            yield return Case("tests", new ModuleTemplateOptions(runtimeTests: true, editorTests: true));
        }

        static TestCaseData Case(string label, ModuleTemplateOptions o) => new TestCaseData(o).SetName($"{{m}}({label})");

        [TestCaseSource(nameof(Selections))]
        public void GeneratedModule_Compiles_AgainstTheFramework(ModuleTemplateOptions options)
        {
            var files = ModuleSourceTemplates.Files(Name, Ns, options);
            Assert.That(files, Is.Not.Empty);

            // M08-24: the module's runtime files go into a runtime assembly, which a player
            // compiles without UnityEditor or NUnit; they must compile without them here too.
            // The test files then compile with everything, as their assemblies do.
            var runtimeFiles = files.Where(f => !IsTestFile(f)).ToList();
            if (runtimeFiles.Count > 0)
                AssertCompiles("runtime files, without editor or test assemblies", runtimeFiles, FrameworkReferences.RequireRuntime());
            AssertCompiles("all files", files, FrameworkReferences.Require());
        }

        static bool IsTestFile(GeneratedFile f) =>
            f.Component == ComponentType.RuntimeTests || f.Component == ComponentType.EditorTests;

        static void AssertCompiles(string what, IReadOnlyList<GeneratedFile> files, List<MetadataReference> references)
        {
            var errors = FrameworkReferences.Compile(files.Select(f => (f.RelativePath, f.Source)), references);

            if (errors.Count > 0)
            {
                var report = string.Join("\n", errors.Select(e => $"{e.Location.SourceTree?.FilePath}: {e.GetMessage()}"));
                var sources = string.Join("\n\n", files.Select(f => $"// ---- {f.RelativePath}\n{f.Source}"));
                Assert.Fail($"{what}: {errors.Count} compiler error(s):\n{report}\n\n{sources}");
            }
        }

        // The split above is only worth something if the runtime set really lacks UnityEditor.
        [Test]
        public void RuntimeReferences_RejectAnEditorOnlyCall()
        {
            const string runtime = "public static class UsesTheEditor { public static void Run() => UnityEditor.EditorApplication.Beep(); }";

            Assert.That(FrameworkReferences.Compile(new[] { ("Runtime.cs", runtime) }, FrameworkReferences.RequireRuntime()), Is.Not.Empty,
                "a runtime source that calls UnityEditor must not compile against the runtime references");
            Assert.That(FrameworkReferences.Compile(new[] { ("Editor.cs", runtime) }, FrameworkReferences.Require()), Is.Empty,
                "with the editor references it compiles, so the failure above is the missing UnityEditor and nothing else");
        }

        // M08-57: an installation ships a CoreModule per player variation; the editor's own
        // copy must win whatever order the directory walk yields.
        [Test]
        public void FindCoreModule_PrefersTheEditorsOwnCopy()
        {
            var root = Path.Combine(Path.GetTempPath(), "strada-coremodule-" + Guid.NewGuid().ToString("N"));
            try
            {
                string Fake(string relative)
                {
                    var path = Path.Combine(root, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllText(path, "");
                    return path;
                }
                Fake("PlaybackEngines/AndroidPlayer/Variations/il2cpp/Managed/UnityEngine.CoreModule.dll");
                Fake("PlaybackEngines/iOSSupport/Variations/il2cpp/Managed/UnityEngine.CoreModule.dll");
                var editor = Fake("Unity.app/Contents/Resources/Scripting/Managed/UnityEngine/UnityEngine.CoreModule.dll");

                Assert.That(FrameworkReferences.FindCoreModule(root), Is.EqualTo(editor));
            }
            finally
            {
                Directory.Delete(root, recursive: true);
            }
        }

        // --- what the module config registers, independent of a Unity toolchain ---------------

        [Test]
        public void ModuleConfig_RegistersOnlyWhatIsGenerated_NoService()
        {
            var o = new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, controller: true);
            var source = ModuleSourceTemplates.ModuleConfig(Name, Ns, o);

            Assert.That(source, Does.Not.Contain("RegisterService"));
            Assert.That(source, Does.Contain("RegisterController<InventoryController>()"));
            Assert.That(source, Does.Contain("patterns.RegisterController(services.Get<InventoryController>())"));
            Assert.That(source, Does.Not.Contain("IInventoryService"));
        }

        [Test]
        public void ModuleConfig_RegistersOnlyWhatIsGenerated_NoController()
        {
            var o = new ModuleTemplateOptions(moduleConfig: true, serviceInterface: true, service: true);
            var source = ModuleSourceTemplates.ModuleConfig(Name, Ns, o);

            Assert.That(source, Does.Contain("RegisterService<IInventoryService, InventoryService>()"));
            Assert.That(source, Does.Contain("patterns.RegisterService(services.Get<IInventoryService>())"));
            Assert.That(source, Does.Not.Contain("Controller"));
        }

        [Test]
        public void ModuleConfig_WithoutInterface_RegistersTheConcreteService()
        {
            var o = new ModuleTemplateOptions(moduleConfig: true, service: true);
            var source = ModuleSourceTemplates.ModuleConfig(Name, Ns, o);

            Assert.That(source, Does.Contain("RegisterService<InventoryService>()"));
            Assert.That(source, Does.Contain("patterns.RegisterService(services.Get<InventoryService>())"));
        }

        [Test]
        public void ModuleConfig_WithNothingToRegister_DoesNotResolveThePatternManager()
        {
            var o = new ModuleTemplateOptions(moduleConfig: true);
            var source = ModuleSourceTemplates.ModuleConfig(Name, Ns, o);

            Assert.That(source, Does.Not.Contain("services.Get<PatternManager>()"));
            Assert.That(source, Does.Not.Contain("using Strada.Core.Patterns;"));
        }

        [Test]
        public void Controller_DerivesFromTheFrameworkAndUsesItsHooks()
        {
            var o = new ModuleTemplateOptions(serviceInterface: true, service: true, controller: true);
            var source = ModuleSourceTemplates.Controller(Name, Ns, o);

            Assert.That(source, Does.Contain("class InventoryController : TickableController"));
            Assert.That(source, Does.Contain("[Inject] private IInventoryService _service;"));
            Assert.That(source, Does.Contain("protected override void OnInitialize()"));
            Assert.That(source, Does.Contain("public override void Tick(float deltaTime)"));
            Assert.That(source, Does.Contain("protected override void OnDispose()"));
            Assert.That(source, Does.Not.Contain("_eventBus"), "EventBus is inherited from Base; a second [Inject] field is not needed");
        }

        [Test]
        public void Controller_WithoutAService_HasNoServiceField()
        {
            var o = new ModuleTemplateOptions(serviceInterface: true, controller: true);
            var source = ModuleSourceTemplates.Controller(Name, Ns, o);

            Assert.That(source, Does.Not.Contain("[Inject]"));
            Assert.That(source, Does.Not.Contain("Service"));
        }

        [Test]
        public void Service_DerivesFromTheFrameworkService()
        {
            var with = ModuleSourceTemplates.Service(Name, Ns, new ModuleTemplateOptions(serviceInterface: true, service: true));
            var without = ModuleSourceTemplates.Service(Name, Ns, new ModuleTemplateOptions(service: true));

            Assert.That(with, Does.Contain("class InventoryService : Service, IInventoryService"));
            Assert.That(without, Does.Contain("class InventoryService : Service"));
            Assert.That(without, Does.Not.Contain("IInventoryService"));
            Assert.That(with, Does.Contain("protected override void OnInitialize()"));
        }

        [Test]
        public void ServiceInterface_ExtendsIService_SoThePatternManagerAcceptsIt()
        {
            var source = ModuleSourceTemplates.ServiceInterface(Name, Ns, new ModuleTemplateOptions(serviceInterface: true));

            Assert.That(source, Does.Contain("interface IInventoryService : IService"));
        }

        [Test]
        public void Files_ProduceOnlyTheSelectedPaths()
        {
            var o = new ModuleTemplateOptions(moduleConfig: true, service: true);
            var paths = ModuleSourceTemplates.Files(Name, Ns, o).Select(f => f.RelativePath).ToList();

            Assert.That(paths, Is.EquivalentTo(new[] { "Scripts/InventoryModuleConfig.cs", "Scripts/Services/InventoryService.cs" }));
        }
    }
}
