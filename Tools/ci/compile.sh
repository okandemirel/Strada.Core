#!/usr/bin/env bash
# Recompiles the package through the synthesised host project and reports only real errors.
#
#   usage: compile.sh <project> [log path]
#
# Exit code: Unity's own exit code when it is non-zero; otherwise 1 when the log holds
# any C# compiler error, 0 when it holds none. It used to echo the errors and exit 0,
# which is how a package that no longer compiled kept reporting a clean build.
set -uo pipefail
. "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/unity-env.sh"
strada_require_editor
PROJ=${1:?project path required}
LOG=${2:-$PROJ/../unity-compile.log}
rm -f "$LOG"
"$UNITY_EDITOR" -batchmode -quit -nographics -silent-crashes \
  -projectPath "$PROJ" -executeMethod CiBuild.CompileOnly -logFile "$LOG" >/dev/null 2>&1
UNITY_EXIT=$?
echo "unity exit: $UNITY_EXIT"
if [ ! -f "$LOG" ]; then
    echo "no editor log was written ($LOG); nothing proves the package compiled"
    [ "$UNITY_EXIT" -ne 0 ] && exit "$UNITY_EXIT"
    exit 1
fi
ERRS=$(grep -oE '[^ ]+\.cs\([0-9]+,[0-9]+\): error [A-Z]+[0-9]+: .*' "$LOG" | sort -u)
if [ -n "$ERRS" ]; then
    echo "$ERRS"
    [ "$UNITY_EXIT" -ne 0 ] && exit "$UNITY_EXIT"
    exit 1
fi
echo "no compiler errors"
exit "$UNITY_EXIT"
