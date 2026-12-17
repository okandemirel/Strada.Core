#!/usr/bin/env bash
# Recompiles the package through the synthesised host project and reports only real errors.
#
#   usage: compile.sh <project> [log path] [extra editor args...]
#
# Exit code: Unity's own exit code when it is non-zero; otherwise 1 when the editor log
# holds any C# compiler error or Unity's own "compilation failed" line, 1 when no log was
# written (nothing proves the package compiled), 0 only when the log exists and holds no
# error. It used to echo the errors and exit 0, which is how a package that no longer
# compiled kept reporting a clean build.
set -uo pipefail
. "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/unity-env.sh"
strada_require_editor
PROJ=${1:?project path required}
LOG=${2:-$PROJ/../unity-compile.log}

# A log left by an earlier run must never stand in for this one.
rm -f "$LOG"
if [ -e "$LOG" ]; then
    echo "cannot remove the previous log ($LOG); refusing to run" >&2
    exit 2
fi

shift 2 2>/dev/null || shift $#
# STRADA_COMPILE_METHOD=CiBuild.CompilePlayerTests also compiles the player scripts with
# their tests (see assemble-bench-project.sh). Extra arguments go to the editor.
"$UNITY_EDITOR" -batchmode -quit -nographics -silent-crashes \
  -projectPath "$PROJ" -executeMethod "${STRADA_COMPILE_METHOD:-CiBuild.CompileOnly}" -logFile "$LOG" "$@" >/dev/null 2>&1
UNITY_EXIT=$?
echo "unity exit: $UNITY_EXIT"

if [ ! -s "$LOG" ]; then
    echo "no editor log was written ($LOG); nothing proves the package compiled"
    [ "$UNITY_EXIT" -ne 0 ] && exit "$UNITY_EXIT"
    exit 1
fi

# Located errors (File.cs(12,5): error CS1002: ...), errors without a location
# (error CS0006: metadata file not found, error CS2008: no source files) and Unity's own
# summary lines. The old pattern required a file location and so missed the other two kinds.
ERRS=$(grep -E '(^|[^A-Za-z])error CS[0-9]{4}:|Scripts have compiler errors|Compilation failed|error: Compilation' "$LOG")
GREP_EXIT=$?
# grep: 0 = matches, 1 = no matches, anything else = it could not read the log. A log that
# cannot be read proves nothing, so that is a gate failure, not "no errors".
if [ "$GREP_EXIT" -gt 1 ]; then
    echo "could not read the editor log ($LOG); nothing proves the package compiled"
    [ "$UNITY_EXIT" -ne 0 ] && exit "$UNITY_EXIT"
    exit 2
fi
if [ "$GREP_EXIT" -eq 0 ]; then
    printf '%s\n' "$ERRS" | sort -u
    [ "$UNITY_EXIT" -ne 0 ] && exit "$UNITY_EXIT"
    exit 1
fi
echo "no compiler errors"
exit "$UNITY_EXIT"
