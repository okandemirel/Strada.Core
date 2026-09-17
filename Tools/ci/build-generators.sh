#!/usr/bin/env bash
# Builds the Roslyn source generators (SourceGeneration~/Strada.SourceGeneration.csproj).
#
#   usage: build-generators.sh [install|verify]
#
#   install  (default) builds and copies the result over Runtime/Analyzers/Strada.SourceGeneration.dll,
#            which is what a developer runs after changing a generator and then commits.
#   verify   builds into a temporary directory and compares it byte for byte with the
#            checked-in DLL, touching nothing in the repository. Exit 1 on any difference.
#            CI runs this; it cannot pass by overwriting the file it is meant to check.
#
# Toolchain: the .NET SDK pinned in global.json (8.0.x) and Roslyn from NuGet, pinned in
# the project to the oldest compiler the analyzer must load in. The build is deterministic
# and path-mapped, so the same sources give the same bytes on every machine — which is the
# only reason `verify` can exist. An earlier version of this script pulled Roslyn and the
# SDK out of a Unity installation; that produced an analyzer no other machine could
# reproduce, and CI turned the resulting build failure into a warning.
set -euo pipefail

MODE=${1:-install}
REPO="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
PROJ="$REPO/SourceGeneration~/Strada.SourceGeneration.csproj"
SHIPPED="$REPO/Runtime/Analyzers/Strada.SourceGeneration.dll"

[ -f "$PROJ" ] || { echo "generator project missing: $PROJ" >&2; exit 1; }
command -v dotnet >/dev/null 2>&1 || {
    echo "dotnet not found. Install the SDK named in $REPO/global.json (https://dot.net/download)" >&2
    echo "or, without admin rights:  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 8.0 --install-dir ~/.dotnet" >&2
    exit 1
}

# global.json is honoured relative to the working directory, so run from the repository
# root and check that the SDK it names is the one that answered; another SDK carries
# another compiler, and another compiler gives other bytes, which `verify` would report as
# a stale DLL.
cd "$REPO"
WANT_SDK=$(sed -n 's/.*"version": *"\([^"]*\)".*/\1/p' global.json | head -1)
HAVE_SDK=$(dotnet --version 2>/dev/null || true)
if [ "$HAVE_SDK" != "$WANT_SDK" ]; then
    echo "global.json pins .NET SDK $WANT_SDK but 'dotnet --version' answers '${HAVE_SDK:-nothing}'." >&2
    echo "Install exactly that version:  curl -sSL https://dot.net/v1/dotnet-install.sh | bash -s -- --version $WANT_SDK --install-dir ~/.dotnet" >&2
    exit 1
fi
echo "dotnet SDK $HAVE_SDK"

case "$MODE" in
    install)
        OUT="$REPO/SourceGeneration~/bin"
        dotnet build "$PROJ" -c Release -o "$OUT" --nologo
        cp "$OUT/Strada.SourceGeneration.dll" "$SHIPPED"
        echo "installed -> Runtime/Analyzers/Strada.SourceGeneration.dll ($(shasum -a 256 "$SHIPPED" | cut -c1-16)...)"
        ;;
    verify)
        OUT="$(mktemp -d "${TMPDIR:-/tmp}/strada-gen.XXXXXX")"
        trap 'rm -rf "$OUT"' EXIT
        dotnet build "$PROJ" -c Release -o "$OUT" --nologo
        [ -f "$OUT/Strada.SourceGeneration.dll" ] || { echo "build produced no Strada.SourceGeneration.dll" >&2; exit 1; }
        [ -f "$SHIPPED" ] || { echo "checked-in analyzer missing: $SHIPPED" >&2; exit 1; }
        if cmp -s "$OUT/Strada.SourceGeneration.dll" "$SHIPPED"; then
            echo "verify: Runtime/Analyzers/Strada.SourceGeneration.dll matches a fresh build"
        else
            echo "verify: Runtime/Analyzers/Strada.SourceGeneration.dll differs from a fresh build." >&2
            echo "        fresh    $(shasum -a 256 "$OUT/Strada.SourceGeneration.dll" | cut -c1-64)" >&2
            echo "        shipped  $(shasum -a 256 "$SHIPPED" | cut -c1-64)" >&2
            echo "        Run Tools/ci/build-generators.sh install and commit the result." >&2
            exit 1
        fi
        ;;
    *)
        echo "usage: build-generators.sh [install|verify]" >&2
        exit 2
        ;;
esac
