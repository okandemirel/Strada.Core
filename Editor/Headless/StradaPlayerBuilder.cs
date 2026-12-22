using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Strada.Core.Editor.Headless
{
    /// <summary>
    /// Build a player with no Editor open.
    ///
    /// The framework's tooling could assemble scenes, run tests and play the
    /// game headlessly, and the only build entry point still needed a live
    /// Editor bridge — so "delivery" meant an Editor project, never a runnable
    /// artifact (audited 2026-09-10). This is the counterpart of
    /// <see cref="StradaSceneBuilder"/> for the build step:
    ///
    ///   Unity -batchmode -nographics -projectPath &lt;project&gt;
    ///         -executeMethod Strada.Core.Editor.Headless.StradaPlayerBuilder.Build
    ///         -stradaTarget android|ios|webgl|windows|macos|linux
    ///         -stradaOutput &lt;dir&gt; -stradaResult result.json -logFile build.log
    ///         [-stradaIosSdk device|simulator]
    ///
    /// -stradaIosSdk is for the ios target only. It picks the SDK of that one export
    /// (a simulator export also gets the simulator architecture of this Mac) and puts
    /// the project's own values back afterwards. Without it the project's Target SDK
    /// decides; the result file states the SDK either way.
    ///
    /// The limit: an editor that is killed or crashes mid-build runs no more code, and
    /// Unity may already have written the overridden values to ProjectSettings.asset.
    /// They stay there until this project next loads in an editor (or runs a build
    /// here), which puts them back from a journal in Library/. Deleting Library/
    /// before that loses the journal.
    ///
    /// No -quit: the builder owns EditorApplication.Exit and its code carries
    /// the verdict. The result file names what was built, how big it is, how
    /// long it took, and every error the build report holds.
    /// </summary>
    public static class StradaPlayerBuilder
    {
        internal const int ExitOk = 0;
        internal const int ExitArgError = 20;
        internal const int ExitNoScenes = 21;
        internal const int ExitBuildFailed = 22;
        internal const int ExitTargetUnsupported = 23;

        /// <summary>The define that compiles the play-through runner (Strada.Core.Play) into a build.</summary>
        public const string PlaythroughDefine = "STRADA_PLAYTHROUGH";

        internal const string IosSdkDevice = "device";
        internal const string IosSdkSimulator = "simulator";

        internal static readonly List<string> Errors = new List<string>();
        private static int _warnings;
        private static bool _playthrough;
        private static string _iosSdk = string.Empty;

        /// <summary>Clears the state one Build leaves behind, so a test can run several.</summary>
        internal static void ResetState()
        {
            Errors.Clear();
            _warnings = 0;
            _playthrough = false;
            _iosSdk = string.Empty;
        }

        public static void Build()
        {
            Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
            string target = ReadArg("-stradaTarget");
            string output = ReadArg("-stradaOutput");
            string resultPath = ReadArg("-stradaResult");
            // The play-through runner is not part of a normal build (H-05): it is compiled
            // in only when the build asks for it, through the STRADA_PLAYTHROUGH define.
            var playthroughArg = ReadArg("-stradaPlaythrough");
            bool playthrough = playthroughArg == "1" || string.Equals(playthroughArg, "true", StringComparison.OrdinalIgnoreCase);
            string iosSdk = ReadArg("-stradaIosSdk");
            var started = DateTime.UtcNow;
            int code;
            string outputPath = null;
            long sizeBytes = 0;
            var scenes = new List<string>();
            string resolvedTarget = target ?? string.Empty;
            try
            {
                code = Run(target, output, playthrough, iosSdk, out outputPath, out sizeBytes, scenes, out resolvedTarget);
            }
            catch (Exception e)
            {
                Errors.Add($"{e.GetType().Name}: {e.Message}");
                code = ExitBuildFailed;
            }
            WriteResult(resultPath, code, resolvedTarget, outputPath, sizeBytes, (long)(DateTime.UtcNow - started).TotalMilliseconds, scenes);
            EditorApplication.Exit(code);
        }

        internal static int Run(string targetName, string output, bool playthrough, out string outputPath, out long sizeBytes, List<string> scenes, out string resolvedTarget)
            => Run(targetName, output, playthrough, null, out outputPath, out sizeBytes, scenes, out resolvedTarget);

        internal static int Run(string targetName, string output, bool playthrough, string iosSdk, out string outputPath, out long sizeBytes, List<string> scenes, out string resolvedTarget)
        {
            // First: everything below reads the project's settings as its own.
            RestoreInterruptedIosSdk();
            _playthrough = playthrough;
            _iosSdk = string.Empty;
            outputPath = null;
            sizeBytes = 0;
            resolvedTarget = targetName ?? string.Empty;
            BuildTarget target;
            BuildTargetGroup group;
            if (!ResolveTarget(targetName, out target, out group, out resolvedTarget))
            {
                Errors.Add($"unknown target '{targetName}' (android, ios, webgl, windows, macos, linux; empty = the project's active target)");
                return ExitArgError;
            }
            var requestedSdk = iosSdk?.Trim().ToLowerInvariant();
            if (requestedSdk != null)
            {
                if (requestedSdk != IosSdkDevice && requestedSdk != IosSdkSimulator)
                {
                    Errors.Add($"unknown -stradaIosSdk '{iosSdk}' (device, simulator)");
                    return ExitArgError;
                }
                if (target != BuildTarget.iOS)
                {
                    Errors.Add($"-stradaIosSdk is valid for the ios target only; this build is for {resolvedTarget}");
                    return ExitArgError;
                }
            }
            if (target == BuildTarget.iOS)
                _iosSdk = requestedSdk ?? (PlayerSettings.iOS.sdkVersion == iOSSdkVersion.SimulatorSDK ? IosSdkSimulator : IosSdkDevice);
            if (!BuildPipeline.IsBuildTargetSupported(group, target))
            {
                Errors.Add($"build target {target} is not supported by this Editor install — the {target} build support module is missing");
                return ExitTargetUnsupported;
            }
            foreach (var s in EditorBuildSettings.scenes)
                if (s.enabled) scenes.Add(s.path);
            if (scenes.Count == 0)
            {
                Errors.Add("Build Settings enables no scene — there is nothing to build");
                return ExitNoScenes;
            }
            // The result reports what the build compiles, not just what the flag asked for.
            _playthrough = CompilesPlaythrough(playthrough,
                PlayerSettings.GetScriptingDefineSymbols(UnityEditor.Build.NamedBuildTarget.FromBuildTargetGroup(group)));
            var dir = string.IsNullOrEmpty(output) ? Path.Combine(Directory.GetCurrentDirectory(), "Builds", resolvedTarget) : output;
            Directory.CreateDirectory(dir);
            var productName = string.IsNullOrEmpty(PlayerSettings.productName) ? "Game" : PlayerSettings.productName;
            var location = LocationFor(target, dir, productName);
            var options = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(),
                locationPathName = location,
                target = target,
                targetGroup = group,
                options = BuildOptions.None,
                extraScriptingDefines = playthrough ? new[] { PlaythroughDefine } : null,
            };
            BuildReport report;
            using (requestedSdk == null ? null : new IosSdkOverride(requestedSdk))
                report = BuildPipeline.BuildPlayer(options);
            var summary = report.summary;
            outputPath = summary.outputPath;
            sizeBytes = (long)summary.totalSize;
            _warnings = summary.totalWarnings;
            foreach (var step in report.steps)
                foreach (var message in step.messages)
                    if (message.type == LogType.Error || message.type == LogType.Exception || message.type == LogType.Assert)
                        Errors.Add($"{step.name}: {message.content}");
            if (summary.result != BuildResult.Succeeded)
            {
                if (Errors.Count == 0) Errors.Add($"build result {summary.result} with {summary.totalErrors} error(s) — see the Unity log");
                return ExitBuildFailed;
            }
            if (sizeBytes == 0 && !string.IsNullOrEmpty(outputPath)) sizeBytes = SizeOnDisk(outputPath);
            return ExitOk;
        }

        private static bool ResolveTarget(string name, out BuildTarget target, out BuildTargetGroup group, out string resolved)
        {
            var key = (name ?? string.Empty).Trim().ToLowerInvariant();
            if (key.Length == 0)
            {
                target = EditorUserBuildSettings.activeBuildTarget;
                group = BuildPipeline.GetBuildTargetGroup(target);
                resolved = target.ToString().ToLowerInvariant();
                return true;
            }
            switch (key)
            {
                case "android": target = BuildTarget.Android; group = BuildTargetGroup.Android; resolved = "android"; return true;
                case "ios": target = BuildTarget.iOS; group = BuildTargetGroup.iOS; resolved = "ios"; return true;
                case "webgl": target = BuildTarget.WebGL; group = BuildTargetGroup.WebGL; resolved = "webgl"; return true;
                case "windows": target = BuildTarget.StandaloneWindows64; group = BuildTargetGroup.Standalone; resolved = "windows"; return true;
                case "macos": target = BuildTarget.StandaloneOSX; group = BuildTargetGroup.Standalone; resolved = "macos"; return true;
                case "linux": target = BuildTarget.StandaloneLinux64; group = BuildTargetGroup.Standalone; resolved = "linux"; return true;
                default: target = BuildTarget.NoTarget; group = BuildTargetGroup.Unknown; resolved = key; return false;
            }
        }

        private static string LocationFor(BuildTarget target, string dir, string productName)
        {
            switch (target)
            {
                case BuildTarget.Android: return Path.Combine(dir, productName + (EditorUserBuildSettings.buildAppBundle ? ".aab" : ".apk"));
                case BuildTarget.iOS: return dir; // an Xcode project folder
                case BuildTarget.WebGL: return dir; // an index.html folder
                case BuildTarget.StandaloneWindows64: return Path.Combine(dir, productName + ".exe");
                case BuildTarget.StandaloneOSX: return Path.Combine(dir, productName + ".app");
                case BuildTarget.StandaloneLinux64: return Path.Combine(dir, productName + ".x86_64");
                default: return Path.Combine(dir, productName);
            }
        }

        private static long SizeOnDisk(string path)
        {
            try
            {
                if (File.Exists(path)) return new FileInfo(path).Length;
                if (!Directory.Exists(path)) return 0;
                return Directory.EnumerateFiles(path, "*", SearchOption.AllDirectories).Sum(f => new FileInfo(f).Length);
            }
            catch { return 0; }
        }

        private static string ReadArg(string flag)
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == flag) return args[i + 1];
            return null;
        }

        /// <summary>
        /// Whether the build compiles the play-through runner in: when the flag asked for it,
        /// or when the project's own scripting defines already contain the define (M07-64).
        /// </summary>
        internal static bool CompilesPlaythrough(bool requested, string projectDefines)
        {
            if (requested) return true;
            if (string.IsNullOrEmpty(projectDefines)) return false;
            foreach (var define in projectDefines.Split(';'))
                if (string.Equals(define.Trim(), PlaythroughDefine, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>The simulator architecture that runs on the Mac this editor is on.</summary>
        internal static AppleMobileArchitectureSimulator SimulatorArchitectureFor(string processorType, RuntimePlatform editor)
        {
            // Apple silicon names itself "Apple ..." under Rosetta too.
            if (processorType != null && processorType.Contains("Apple")) return AppleMobileArchitectureSimulator.ARM64;
            // Not a Mac: the Mac that will compile the export is unknown.
            return editor == RuntimePlatform.OSXEditor ? AppleMobileArchitectureSimulator.X86_64 : AppleMobileArchitectureSimulator.Universal;
        }

        /// <summary>Exists only while a build overrides the iOS SDK, or after an editor died doing it.</summary>
        internal static string IosSdkJournalPath =>
            Path.Combine(Application.dataPath, "..", "Library", "StradaIosSdkOverride.txt");

        /// <summary>
        /// Puts back what an editor that died mid-build left overridden. Only a value that
        /// still is the overridden one is touched: any other was set since then.
        /// </summary>
        internal static void RestoreInterruptedIosSdk()
        {
            var path = IosSdkJournalPath;
            if (!File.Exists(path)) return;
            // The project's sdk and architecture, then the ones the build set.
            var fields = File.ReadAllText(path).Split(' ');
            var v = new int[4];
            // An unreadable journal was cut short while being written, before anything changed.
            if (fields.Length == v.Length && fields.Select((f, i) => int.TryParse(f, out v[i])).All(ok => ok))
            {
                if ((int)PlayerSettings.iOS.sdkVersion == v[2]) PlayerSettings.iOS.sdkVersion = (iOSSdkVersion)v[0];
                if ((int)PlayerSettings.iOS.simulatorSdkArchitecture == v[3])
                    PlayerSettings.iOS.simulatorSdkArchitecture = (AppleMobileArchitectureSimulator)v[1];
                AssetDatabase.SaveAssets();
                Debug.LogWarning("[Strada] A build that overrode the iOS SDK did not finish; the project's own values are back.");
            }
            File.Delete(path);
        }

        [InitializeOnLoadMethod]
        private static void RestoreOnEditorLoad()
        {
            // An asset import worker loads this assembly too, possibly while a build runs.
            if (!AssetDatabase.IsAssetImportWorkerProcess()) RestoreInterruptedIosSdk();
        }

        /// <summary>The iOS SDK of one build; Dispose puts the project's own values back.</summary>
        internal sealed class IosSdkOverride : IDisposable
        {
            private readonly iOSSdkVersion _sdk = PlayerSettings.iOS.sdkVersion;
            private readonly AppleMobileArchitectureSimulator _architecture = PlayerSettings.iOS.simulatorSdkArchitecture;

            public IosSdkOverride(string sdk)
            {
                bool simulator = sdk == IosSdkSimulator;
                var target = simulator ? iOSSdkVersion.SimulatorSDK : iOSSdkVersion.DeviceSDK;
                var architecture = simulator
                    ? SimulatorArchitectureFor(SystemInfo.processorType, Application.platform)
                    : _architecture;
                // Before the settings change: a killed editor never reaches Dispose.
                File.WriteAllText(IosSdkJournalPath,
                    $"{(int)_sdk} {(int)_architecture} {(int)target} {(int)architecture}");
                PlayerSettings.iOS.sdkVersion = target;
                PlayerSettings.iOS.simulatorSdkArchitecture = architecture;
            }

            public void Dispose()
            {
                PlayerSettings.iOS.sdkVersion = _sdk;
                PlayerSettings.iOS.simulatorSdkArchitecture = _architecture;
                // The build may have written the overridden values to disk.
                AssetDatabase.SaveAssets();
                File.Delete(IosSdkJournalPath);
            }
        }

        internal static void WriteResult(string path, int code, string target, string outputPath, long sizeBytes, long durationMs, List<string> scenes)
        {
            if (string.IsNullOrEmpty(path)) return;
            var sb = new StringBuilder();
            sb.Append("{\"built\":").Append(code == ExitOk ? "true" : "false");
            sb.Append(",\"exitCode\":").Append(code);
            sb.Append(",\"playthrough\":").Append(_playthrough ? "true" : "false");
            sb.Append(",\"target\":").Append(Quote(target));
            sb.Append(",\"iosSdk\":").Append(Quote(_iosSdk));
            sb.Append(",\"outputPath\":").Append(Quote(outputPath ?? string.Empty));
            sb.Append(",\"sizeBytes\":").Append(sizeBytes);
            sb.Append(",\"durationMs\":").Append(durationMs);
            sb.Append(",\"warnings\":").Append(_warnings);
            sb.Append(",\"scenes\":[").Append(string.Join(",", scenes.Select(Quote))).Append(']');
            sb.Append(",\"errors\":[").Append(string.Join(",", Errors.Select(Quote))).Append("]}");
            try { File.WriteAllText(path, sb.ToString()); } catch { /* the exit code still carries the verdict */ }
        }

        // Every control character, not just \n: exception messages land in "errors" (M10-61).
        private static string Quote(string s) => CodeGen.JsonText.Quote(s);
    }
}
