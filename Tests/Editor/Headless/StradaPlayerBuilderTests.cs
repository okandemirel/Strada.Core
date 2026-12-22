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
        private iOSSdkVersion _sdk;
        private AppleMobileArchitectureSimulator _architecture;

        [SetUp]
        public void SetUp()
        {
            StradaPlayerBuilder.ResetState();
            _scenes = EditorBuildSettings.scenes;
            _sdk = PlayerSettings.iOS.sdkVersion;
            _architecture = PlayerSettings.iOS.simulatorSdkArchitecture;
        }

        [TearDown]
        public void TearDown()
        {
            File.Delete(StradaPlayerBuilder.IosSdkJournalPath);
            EditorBuildSettings.scenes = _scenes;
            PlayerSettings.iOS.sdkVersion = _sdk;
            PlayerSettings.iOS.simulatorSdkArchitecture = _architecture;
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
        public void AnUnknownIosSdk_IsAnArgumentError()
        {
            var code = StradaPlayerBuilder.Run("ios", null, false, "emulator", out _, out _, new List<string>(), out _);

            Assert.That(code, Is.EqualTo(StradaPlayerBuilder.ExitArgError));
            Assert.That(StradaPlayerBuilder.Errors[0], Does.Contain("unknown -stradaIosSdk 'emulator'"));
        }

        [TestCase("android")]
        [TestCase("webgl")]
        [TestCase("macos")]
        public void TheIosSdk_IsRefusedForAnyOtherTarget(string target)
        {
            var code = StradaPlayerBuilder.Run(target, null, false, "simulator", out _, out _, new List<string>(), out _);

            Assert.That(code, Is.EqualTo(StradaPlayerBuilder.ExitArgError));
            Assert.That(StradaPlayerBuilder.Errors[0], Does.Contain("ios target only"));
            Assert.That(ResultJson(code, target), Does.Contain("\"iosSdk\":\"\""));
        }

        // No enabled scene (or no iOS module) stops each of these before a build starts.
        [TestCase("simulator", iOSSdkVersion.DeviceSDK, "simulator")]
        [TestCase("device", iOSSdkVersion.SimulatorSDK, "device")]
        [TestCase(null, iOSSdkVersion.DeviceSDK, "device")]
        [TestCase(null, iOSSdkVersion.SimulatorSDK, "simulator")]
        public void TheResult_StatesTheSdk_AndARefusalLeavesTheProjectsOwn(string argument, iOSSdkVersion projects, string stated)
        {
            EditorBuildSettings.scenes = new EditorBuildSettingsScene[0];
            PlayerSettings.iOS.sdkVersion = projects;

            var code = StradaPlayerBuilder.Run("ios", null, false, argument, out _, out _, new List<string>(), out _);

            Assert.That(code, Is.Not.EqualTo(StradaPlayerBuilder.ExitOk));
            Assert.That(ResultJson(code, "ios"), Does.Contain("\"iosSdk\":\"" + stated + "\""));
            Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(projects));
        }

        [Test]
        public void TheSdkOverride_SetsOneBuildsValues_AndPutsTheProjectsBack()
        {
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.Universal;

            using (new StradaPlayerBuilder.IosSdkOverride("simulator"))
            {
                Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.SimulatorSDK));
                Assert.That(PlayerSettings.iOS.simulatorSdkArchitecture,
                    Is.EqualTo(StradaPlayerBuilder.SimulatorArchitectureFor(SystemInfo.processorType, Application.platform)));
            }

            Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.DeviceSDK));
            Assert.That(PlayerSettings.iOS.simulatorSdkArchitecture, Is.EqualTo(AppleMobileArchitectureSimulator.Universal));
        }

        [Test]
        public void TheSdkOverride_PutsTheProjectsValuesBack_WhenTheBuildThrows()
        {
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;

            Assert.Throws<System.InvalidOperationException>(() =>
            {
                using (new StradaPlayerBuilder.IosSdkOverride("device"))
                {
                    Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.DeviceSDK));
                    throw new System.InvalidOperationException("build failed");
                }
            });

            Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.SimulatorSDK));
        }

        // An editor killed mid-build never runs Dispose: an override nobody disposes is that state.
        [TestCase("ios", null)]
        [TestCase("ios", "simulator")]
        [TestCase("android", null)]
        public void TheNextBuild_AfterAKilledEditor_StartsFromTheProjectsOwnValues(string target, string argument)
        {
            EditorBuildSettings.scenes = new EditorBuildSettingsScene[0];
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.Universal;
            _ = new StradaPlayerBuilder.IosSdkOverride("simulator");

            var code = StradaPlayerBuilder.Run(target, null, false, argument, out _, out _, new List<string>(), out _);

            Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.DeviceSDK));
            Assert.That(PlayerSettings.iOS.simulatorSdkArchitecture, Is.EqualTo(AppleMobileArchitectureSimulator.Universal));
            if (target == "ios")
                Assert.That(ResultJson(code, target), Does.Contain("\"iosSdk\":\"" + (argument ?? "device") + "\""));
        }

        // The values may already be back (unity_build_player repairs the file itself), or
        // someone may have set others since. Neither is the journal's to undo, then or later.
        [Test]
        public void TheRecovery_TouchesOnlyWhatTheBuildStillOverrides_AndRunsOnce()
        {
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.iOS.simulatorSdkArchitecture = AppleMobileArchitectureSimulator.Universal;
            _ = new StradaPlayerBuilder.IosSdkOverride("simulator");
            var setSince = PlayerSettings.iOS.simulatorSdkArchitecture == AppleMobileArchitectureSimulator.ARM64
                ? AppleMobileArchitectureSimulator.X86_64 : AppleMobileArchitectureSimulator.ARM64;
            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.DeviceSDK;
            PlayerSettings.iOS.simulatorSdkArchitecture = setSince;

            StradaPlayerBuilder.RestoreInterruptedIosSdk();

            Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.DeviceSDK));
            Assert.That(PlayerSettings.iOS.simulatorSdkArchitecture, Is.EqualTo(setSince));
            Assert.That(File.Exists(StradaPlayerBuilder.IosSdkJournalPath), Is.False);
        }

        [Test]
        public void AFinishedBuild_LeavesNoJournal_AndACutShortOneChangesNothing()
        {
            using (new StradaPlayerBuilder.IosSdkOverride("simulator"))
                Assert.That(File.Exists(StradaPlayerBuilder.IosSdkJournalPath), Is.True);
            Assert.That(File.Exists(StradaPlayerBuilder.IosSdkJournalPath), Is.False);

            PlayerSettings.iOS.sdkVersion = iOSSdkVersion.SimulatorSDK;
            File.WriteAllText(StradaPlayerBuilder.IosSdkJournalPath, "988 ");
            StradaPlayerBuilder.RestoreInterruptedIosSdk();

            Assert.That(PlayerSettings.iOS.sdkVersion, Is.EqualTo(iOSSdkVersion.SimulatorSDK));
            Assert.That(File.Exists(StradaPlayerBuilder.IosSdkJournalPath), Is.False);
        }

        [TestCase("Apple M1 Pro", RuntimePlatform.OSXEditor, AppleMobileArchitectureSimulator.ARM64)]
        [TestCase("Intel(R) Core(TM) i9-9980HK", RuntimePlatform.OSXEditor, AppleMobileArchitectureSimulator.X86_64)]
        [TestCase("AMD Ryzen 9", RuntimePlatform.WindowsEditor, AppleMobileArchitectureSimulator.Universal)]
        public void TheSimulatorArchitecture_IsTheOneThisKindOfMacRuns(string processor, RuntimePlatform editor, AppleMobileArchitectureSimulator expected)
        {
            Assert.That(StradaPlayerBuilder.SimulatorArchitectureFor(processor, editor), Is.EqualTo(expected));
        }

        private static string ResultJson(int code, string target)
        {
            var path = Path.Combine(Application.temporaryCachePath, "strada-build-sdk-test.json");
            try
            {
                StradaPlayerBuilder.WriteResult(path, code, target, null, 0, 1, new List<string>());
                return File.ReadAllText(path);
            }
            finally
            {
                if (File.Exists(path)) File.Delete(path);
            }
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
