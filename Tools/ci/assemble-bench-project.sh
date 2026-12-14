#!/usr/bin/env bash
# Synthesises a Unity host project that references com.strada.core as a local package,
# so that Unity's Test Runner can discover and execute the package's tests.
#
# The package repo deliberately contains no Assets/ or ProjectSettings/, so no Unity
# binary can open it directly. This script builds the missing shell around it.
#
#   usage: assemble-bench-project.sh <package-root> <output-project-dir>
set -euo pipefail

PKG_ROOT="${1:?package root required}"
PROJ="${2:?output project dir required}"

PKG_ROOT="$(cd "$PKG_ROOT" && pwd)"

rm -rf "$PROJ"
mkdir -p "$PROJ/Assets" "$PROJ/Packages" "$PROJ/ProjectSettings"

# --- Packages/manifest.json -------------------------------------------------
# `testables` is mandatory: without it the Test Runner does not discover tests
# inside a file:-referenced package, and the whole run silently reports 0 tests.
cat > "$PROJ/Packages/manifest.json" <<JSON
{
  "dependencies": {
    "com.strada.core": "file:$PKG_ROOT",
    "com.unity.burst": "1.8.24",
    "com.unity.collections": "2.5.1",
    "com.unity.test-framework": "1.4.5",
    "com.unity.test-framework.performance": "3.1.0",
    "com.unity.modules.jsonserialize": "1.0.0",
    "com.unity.modules.imgui": "1.0.0",
    "com.unity.modules.uielements": "1.0.0",
    "com.unity.modules.ui": "1.0.0",
    "com.unity.modules.physics": "1.0.0",
    "com.unity.modules.animation": "1.0.0",
    "com.unity.modules.unitywebrequest": "1.0.0",
    "com.unity.modules.particlesystem": "1.0.0",
    "com.unity.modules.screencapture": "1.0.0"
  },
  "testables": [
    "com.strada.core"
  ]
}
JSON

# --- ProjectSettings --------------------------------------------------------
# The Unity CLI's `test --allow-install` provisions whatever version is named here, so a
# machine that only has another editor installed (a developer's 6000.3, say) needs to be
# able to point the host project at it. STRADA_UNITY_VERSION is the same variable
# unity-env.sh reads, so one export steers both this file and the editor lookup.
cat > "$PROJ/ProjectSettings/ProjectVersion.txt" <<TXT
m_EditorVersion: ${STRADA_UNITY_VERSION:-6000.5.7f1}
TXT

cat > "$PROJ/ProjectSettings/ProjectSettings.asset" <<'YAML'
%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!129 &1
PlayerSettings:
  m_ObjectHideFlags: 0
  serializedVersion: 26
  productName: StradaBench
  companyName: Strada
  apiCompatibilityLevel: 6
  scriptingBackend: {}
  gcIncremental: 1
  activeInputHandler: 0
YAML
if [ "${STRADA_PLAYTHROUGH_DEFINE:-1}" != "0" ]; then
  # The play-through runner and its tests compile only behind this define (H-05). Set
  # STRADA_PLAYTHROUGH_DEFINE=0 to assemble the project a consumer without it sees.
  printf '  scriptingDefineSymbols:\n    Standalone: STRADA_PLAYTHROUGH\n' >> "$PROJ/ProjectSettings/ProjectSettings.asset"
fi

# --- CI build helper (IL2CPP config cannot be set from the CLI) -------------
mkdir -p "$PROJ/Assets/Editor"
cat > "$PROJ/Assets/Editor/CiBuild.cs" <<'CSHARP'
using UnityEditor;
using UnityEditor.Build;

public static class CiBuild
{
    public static void ConfigureIl2Cpp()
    {
        var nbt = NamedBuildTarget.Standalone;
        PlayerSettings.SetScriptingBackend(nbt, ScriptingImplementation.IL2CPP);
        PlayerSettings.SetIl2CppCompilerConfiguration(nbt, Il2CppCompilerConfiguration.Master);
        PlayerSettings.SetIl2CppCodeGeneration(nbt, UnityEditor.Build.Il2CppCodeGeneration.OptimizeSpeed);
        PlayerSettings.SetManagedStrippingLevel(nbt, ManagedStrippingLevel.Low);
        PlayerSettings.SetApiCompatibilityLevel(nbt, ApiCompatibilityLevel.NET_Standard);
        EditorUserBuildSettings.development = false;
    }

    // Compile-only gate. Compilation already happened during project load, so if we
    // reach this method at all every assembly built; Unity exits non-zero on its own
    // ("Scripts have compiler errors.") when it did not.
    public static void CompileOnly()
    {
        EditorApplication.Exit(0);
    }

    // M09-04: the editor compiles every assembly with UNITY_EDITOR defined, so a test that
    // calls an editor-only member still builds there and fails only when a player is built
    // with its tests (the IL2CPP job). This builds a player with its test assemblies, which
    // compiles every runtime and test assembly as the player sees them, and does not run it.
    // The target is -stradaPlayerTarget <BuildTarget> (default: the editor's active target,
    // whose Mono player support ships with the editor). PlayerBuildInterface.CompilePlayerScripts
    // would be faster but has no public option that includes the test assemblies.
    // Compiler errors land in the log as "error CS...", which compile.sh turns into exit 1.
    public static void CompilePlayerTests()
    {
        var target = EditorUserBuildSettings.activeBuildTarget;
        var args = System.Environment.GetCommandLineArgs();
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == "-stradaPlayerTarget") target = (BuildTarget)System.Enum.Parse(typeof(BuildTarget), args[i + 1]);

        // A player needs a scene; an empty one is enough.
        const string scenePath = "Assets/CiEmpty.unity";
        var scene = UnityEditor.SceneManagement.EditorSceneManager.NewScene(
            UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.SceneManagement.EditorSceneManager.SaveScene(scene, scenePath);

        var output = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "strada-player-tests-" + target, "Player");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scenePath },
            target = target,
            targetGroup = BuildPipeline.GetBuildTargetGroup(target),
            locationPathName = output,
            options = BuildOptions.IncludeTestAssemblies | BuildOptions.Development,
        });
        UnityEngine.Debug.Log("[CiBuild] player build with tests for " + target + ": " + report.summary.result
            + ", " + report.summary.totalErrors + " error(s)");
        if (report.summary.result != UnityEditor.Build.Reporting.BuildResult.Succeeded)
        {
            UnityEngine.Debug.LogError("[CiBuild] Compilation failed: the player build with tests did not succeed for " + target);
            EditorApplication.Exit(1);
            return;
        }
        EditorApplication.Exit(0);
    }
}
CSHARP

echo "Host project assembled at: $PROJ"
echo "  package  : $PKG_ROOT"
echo "  testables: com.strada.core"
