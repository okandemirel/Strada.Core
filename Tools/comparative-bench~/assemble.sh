#!/usr/bin/env bash
# Assembles a Unity project that holds Strada.Core AND the frameworks it is compared with,
# plus the comparative suite, so every number comes from one machine, one editor, one
# interleaved run.
#
#   usage: assemble.sh <output-project-dir>
#   env:   STRADA_COMPETITORS_DIR  where the competitor checkouts live (cloned if missing)
#          STRADA_UNITY_VERSION    editor version for ProjectVersion.txt (default 6000.5.7f1)
#
# Competitors (git, shallow, sparse, default branch; the commit of each is written to
# <competitors>/versions.txt): VContainer, Reflex, Extenject (Zenject), MessagePipe,
# UniTask and Addressables (Extenject's assembly references both). Unity Entities comes from the
# registry. Nothing here touches the package under test.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
PKG_ROOT="$(cd "$HERE/../.." && pwd)"
PROJ="${1:?output project dir}"
COMP="${STRADA_COMPETITORS_DIR:-$PROJ/../competitors}"
mkdir -p "$COMP"
: > "$COMP/versions.txt"

fetch() {
    local nm=$1 url=$2 sub=$3
    if [ ! -d "$COMP/$nm/.git" ]; then
        rm -rf "$COMP/$nm"
        git clone -q --depth 1 --filter=blob:none --sparse "$url" "$COMP/$nm"
        (cd "$COMP/$nm" && git sparse-checkout set "$sub" >/dev/null)
    fi
    [ -f "$COMP/$nm/$sub/package.json" ] || { echo "no package.json at $COMP/$nm/$sub" >&2; exit 2; }
    printf "%s %s %s\n" "$nm" "$(cd "$COMP/$nm" && git rev-parse --short HEAD)" "$(grep -o '"version": *"[^"]*"' "$COMP/$nm/$sub/package.json" | head -1)" >> "$COMP/versions.txt"
    echo "$COMP/$nm/$sub"
}

VCONTAINER=$(fetch vcontainer https://github.com/hadashiA/VContainer.git VContainer/Assets/VContainer)
REFLEX=$(fetch reflex https://github.com/gustavopsantos/Reflex.git Assets/Reflex)
ZENJECT=$(fetch zenject https://github.com/Mathijs-Bakker/Extenject.git UnityProject/Assets/Plugins/Zenject)
MESSAGEPIPE=$(fetch messagepipe https://github.com/Cysharp/MessagePipe.git src/MessagePipe.Unity/Assets/Plugins/MessagePipe)
UNITASK=$(fetch unitask https://github.com/Cysharp/UniTask.git src/UniTask/Assets/Plugins/UniTask)

mkdir -p "$PROJ/Assets" "$PROJ/Packages" "$PROJ/ProjectSettings"
cat > "$PROJ/Packages/manifest.json" <<JSON
{
  "dependencies": {
    "com.strada.core": "file:$PKG_ROOT",
    "jp.hadashikick.vcontainer": "file:$VCONTAINER",
    "com.gustavopsantos.reflex": "file:$REFLEX",
    "com.svermeulen.extenject": "file:$ZENJECT",
    "com.cysharp.messagepipe": "file:$MESSAGEPIPE",
    "com.cysharp.unitask": "file:$UNITASK",
    "com.unity.addressables": "2.6.0",
    "com.unity.entities": "1.3.8",
    "com.unity.burst": "1.8.24",
    "com.unity.collections": "2.5.1",
    "com.unity.mathematics": "1.3.2",
    "com.unity.test-framework": "1.4.5",
    "com.unity.modules.jsonserialize": "1.0.0",
    "com.unity.modules.imgui": "1.0.0",
    "com.unity.modules.uielements": "1.0.0",
    "com.unity.modules.ui": "1.0.0",
    "com.unity.modules.physics": "1.0.0",
    "com.unity.modules.animation": "1.0.0",
    "com.unity.modules.unitywebrequest": "1.0.0",
    "com.unity.modules.particlesystem": "1.0.0",
    "com.unity.modules.screencapture": "1.0.0"
  }
}
JSON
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
  productName: StradaComparative
  companyName: Strada
  apiCompatibilityLevel: 6
  scriptingBackend: {}
  gcIncremental: 1
  activeInputHandler: 0
YAML
rm -rf "$PROJ/Assets/ComparativeBench"
# Reflex asserts on a ReflexSettings asset in Resources (its logger reads the log level from it).
# LogLevel Error keeps its logging out of the measurements.
mkdir -p "$PROJ/Assets/Resources"
REFLEX_SETTINGS_GUID=$(grep -o "guid: [0-9a-f]*" "$REFLEX/Configuration/ReflexSettings.cs.meta" | cut -d" " -f2)
cat > "$PROJ/Assets/Resources/ReflexSettings.asset" <<YAML
%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!114 &11400000
MonoBehaviour:
  m_ObjectHideFlags: 0
  m_CorrespondingSourceObject: {fileID: 0}
  m_PrefabInstance: {fileID: 0}
  m_PrefabAsset: {fileID: 0}
  m_GameObject: {fileID: 0}
  m_Enabled: 1
  m_EditorHideFlags: 0
  m_Script: {fileID: 11500000, guid: $REFLEX_SETTINGS_GUID, type: 3}
  m_Name: ReflexSettings
  <LogLevel>k__BackingField: 2
  <RootScopes>k__BackingField: []
YAML
cp -R "$HERE/Suite" "$PROJ/Assets/ComparativeBench"
# Tools/ci/compile.sh runs -executeMethod CiBuild.CompileOnly. Reaching it means every
# assembly compiled; without the class the editor exits 1 even on a clean build.
mkdir -p "$PROJ/Assets/Editor"
cat > "$PROJ/Assets/Editor/CiBuild.cs" <<'CSHARP'
public static class CiBuild
{
    public static void CompileOnly() => UnityEditor.EditorApplication.Exit(0);
}
CSHARP
echo "Comparative project assembled at: $PROJ"
echo "  competitors: $COMP"
