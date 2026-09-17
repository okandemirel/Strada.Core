using System.Collections.Generic;
using System.IO;
using NUnit.Framework;
using Strada.Core.Editor.Headless;
using UnityEditor;
using UnityEngine;

namespace Strada.Core.Editor.Tests.Headless
{
    /// <summary>
    /// H-07: the headless builder's refusals. Each ends in a distinct non-zero code and a
    /// line in the result, before any build starts. A failing BuildPlayer itself is not
    /// exercised here — it needs a real build, which belongs to the CI build job.
    /// </summary>
    [TestFixture]
    public class StradaPlayerBuilderTests
    {
        private EditorBuildSettingsScene[] _scenes;

        [SetUp]
        public void SetUp()
        {
            StradaPlayerBuilder.ResetState();
            _scenes = EditorBuildSettings.scenes;
        }

        [TearDown]
        public void TearDown()
        {
            EditorBuildSettings.scenes = _scenes;
            StradaPlayerBuilder.ResetState();
        }

        [Test]
        public void UnknownTarget_IsAnArgumentError()
        {
            var scenes = new List<string>();
            var code = StradaPlayerBuilder.Run("amiga", null, false, out _, out _, scenes, out var resolved);

            Assert.That(code, Is.EqualTo(StradaPlayerBuilder.ExitArgError));
            Assert.That(resolved, Is.EqualTo("amiga"));
            Assert.That(StradaPlayerBuilder.Errors, Has.Count.EqualTo(1));
            Assert.That(StradaPlayerBuilder.Errors[0], Does.Contain("unknown target 'amiga'"));
        }

        [Test]
        public void ATargetWhoseModuleIsNotInstalled_IsRefusedBeforeBuilding()
        {
            string missing = null;
            foreach (var (name, target, group) in new[]
            {
                ("android", BuildTarget.Android, BuildTargetGroup.Android),
                ("ios", BuildTarget.iOS, BuildTargetGroup.iOS),
                ("webgl", BuildTarget.WebGL, BuildTargetGroup.WebGL),
                ("windows", BuildTarget.StandaloneWindows64, BuildTargetGroup.Standalone),
                ("linux", BuildTarget.StandaloneLinux64, BuildTargetGroup.Standalone),
            })
            {
                if (!BuildPipeline.IsBuildTargetSupported(group, target)) { missing = name; break; }
            }
            Assume.That(missing, Is.Not.Null, "every candidate platform module is installed on this editor; nothing to refuse");

            var code = StradaPlayerBuilder.Run(missing, null, false, out _, out _, new List<string>(), out _);

            Assert.That(code, Is.EqualTo(StradaPlayerBuilder.ExitTargetUnsupported));
            Assert.That(StradaPlayerBuilder.Errors[0], Does.Contain("build support module is missing"));
        }

        [Test]
        public void NoEnabledScene_IsRefusedBeforeBuilding()
        {
            EditorBuildSettings.scenes = new EditorBuildSettingsScene[0];

            var code = StradaPlayerBuilder.Run("", null, false, out _, out _, new List<string>(), out _);

            Assert.That(code, Is.EqualTo(StradaPlayerBuilder.ExitNoScenes));
            Assert.That(StradaPlayerBuilder.Errors[0], Does.Contain("no scene"));
        }

        [Test]
        public void ResultFile_CarriesTheVerdictAndTheErrors()
        {
            var path = Path.Combine(Application.temporaryCachePath, "strada-build-result-test.json");
            try
            {
                StradaPlayerBuilder.Errors.Add("something \"quoted\"");
                StradaPlayerBuilder.WriteResult(path, StradaPlayerBuilder.ExitNoScenes, "macos", null, 0, 12, new List<string> { "Assets/A.unity" });

                var json = File.ReadAllText(path);
                Assert.That(json, Does.Contain("\"built\":false"));
                Assert.That(json, Does.Contain("\"exitCode\":21"));
                Assert.That(json, Does.Contain("\"playthrough\":false"));
                Assert.That(json, Does.Contain("\"target\":\"macos\""));
                Assert.That(json, Does.Contain("\"scenes\":[\"Assets/A.unity\"]"));
                Assert.That(json, Does.Contain("\"errors\":[\"something \\\"quoted\\\"\"]"));
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
        }
    }
}
