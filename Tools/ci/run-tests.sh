#!/usr/bin/env bash
# Runs the package test suite through the synthesised host project.
#
#   usage: run-tests.sh <project> [editmode|playmode] [extra editor args...]
#
# Extra arguments are forwarded to the editor, e.g.
#   run-tests.sh /tmp/StradaBench playmode -testCategory "NoAlloc"
#
# Uses `unity test` when the Unity CLI is installed and falls back to driving the editor
# in batchmode otherwise. Both paths write the same NUnit XML, which the summary below
# parses, so the output is identical either way.
#
# EXIT CODE IS THE VERDICT. This script used to print Unity's exit code and then exit 0
# whatever happened — a crashed editor, a missing results file and a failing test all
# looked green to CI. The gate now is, in order:
#   Unity exited non-zero          -> that exit code (a passing XML does not override it)
#   results file missing/unparsable -> 2
#   zero tests ran                  -> 3  (a host project without `testables` reports 0)
#   any failed or inconclusive test -> 1
#   otherwise                       -> 0
# Tools/ci/tests/run-tests-gate.sh exercises every row of that table without Unity.
set -uo pipefail
. "$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)/unity-env.sh"

PROJ=${1:?project path required}
MODE=${2:-editmode}
OUT="$PROJ/../test-$MODE.xml"
LOG="$PROJ/../test-$MODE.log"
shift 2 || true

# Kills a hung editor rather than letting a CI job sit until the runner's own limit.
: "${STRADA_TEST_TIMEOUT:=1800}"

# A results file left by an earlier run must never stand in for this one.
rm -f "$OUT"

if [ -n "$UNITY_CLI" ]; then
    # The CLI wants EditMode/PlayMode; this script's own argument is lowercase.
    case "$MODE" in
        editmode) CLI_MODE=EditMode ;;
        playmode) CLI_MODE=PlayMode ;;
        *)        echo "unknown mode '$MODE' (expected editmode or playmode)" >&2; exit 2 ;;
    esac

    # --allow-install provisions the editor named in the project's ProjectVersion.txt, which
    # is what makes a clean CI runner work with no separate install step. Arguments after
    # `--` are handed to the editor unchanged, which is how -testCategory still works.
    UNITY_NO_BANNER=1 UNITY_NON_INTERACTIVE=1 \
    "$UNITY_CLI" test "$PROJ" \
        --mode "$CLI_MODE" \
        --output "$OUT" \
        --timeout "$STRADA_TEST_TIMEOUT" \
        --allow-install \
        -- -nographics -silent-crashes -accept-apiupdate "$@" >"$LOG" 2>&1
    UNITY_EXIT=$?
    echo "unity test exit: $UNITY_EXIT"
else
    strada_require_editor
    "$UNITY_EDITOR" -batchmode -nographics -silent-crashes -accept-apiupdate \
      -projectPath "$PROJ" -runTests -testPlatform "$MODE" \
      -testResults "$OUT" -logFile "$LOG" "$@" >/dev/null 2>&1
    UNITY_EXIT=$?
    echo "unity exit: $UNITY_EXIT"
fi

# --- results summary and gate ----------------------------------------------------------------
# Pure shell on purpose: python3 is not a given on every developer machine (macOS gates it
# behind the Xcode licence), and a summary that cannot run must not turn into a pass.

# Prints the first value of attribute $2 on tag text $1; empty when absent.
xml_attr() {
    printf '%s' "$1" | grep -oE " $2=\"[^\"]*\"" | head -1 | sed -E 's/.*="([^"]*)"/\1/'
}

is_number() { [[ "$1" =~ ^[0-9]+$ ]]; }

# Sets GATE to the verdict for the results file. Prints the summary.
summarize_results() {
    local xml=$1 flat root total passed failed skipped inconclusive duration
    if [ ! -f "$xml" ]; then
        echo "results: file missing ($xml)"
        GATE=2; return
    fi
    if command -v xmllint >/dev/null 2>&1 && ! xmllint --noout "$xml" 2>/dev/null; then
        echo "results: not well-formed XML ($xml)"
        GATE=2; return
    fi
    flat=$(tr '\n\r' '  ' < "$xml")
    root=$(printf '%s' "$flat" | grep -oE '<test-run[^>]*>' | head -1)
    if [ -z "$root" ]; then
        echo "results: no <test-run> root element ($xml)"
        GATE=2; return
    fi
    total=$(xml_attr "$root" total)
    passed=$(xml_attr "$root" passed)
    failed=$(xml_attr "$root" failed)
    skipped=$(xml_attr "$root" skipped)
    inconclusive=$(xml_attr "$root" inconclusive)
    duration=$(xml_attr "$root" duration)
    for v in "$total" "$passed" "$failed" "$inconclusive"; do
        if ! is_number "$v"; then
            echo "results: test-run counts are missing or not numeric (total='$total' passed='$passed' failed='$failed' inconclusive='$inconclusive')"
            GATE=2; return
        fi
    done
    echo "total=$total passed=$passed failed=$failed skipped=${skipped:-?} inconclusive=$inconclusive duration=${duration:-?}s"
    printf '%s' "$flat" | grep -oE '<test-case[^>]*>' | while read -r tc; do
        case "$(xml_attr "$tc" result)" in
            Passed|Skipped) ;;
            *) echo "FAIL $(xml_attr "$tc" fullname) :: $(xml_attr "$tc" result)" ;;
        esac
    done
    if [ "$total" -eq 0 ]; then
        echo "results: zero tests ran — the host project is missing 'testables' or the platform filter found nothing"
        GATE=3; return
    fi
    if [ "$failed" -gt 0 ] || [ "$inconclusive" -gt 0 ]; then
        GATE=1; return
    fi
    GATE=0
}

GATE=2
summarize_results "$OUT"

if [ "$UNITY_EXIT" -ne 0 ]; then
    echo "verdict: FAIL (unity exit $UNITY_EXIT)"
    exit "$UNITY_EXIT"
fi
case "$GATE" in
    0) echo "verdict: PASS" ;;
    *) echo "verdict: FAIL (gate $GATE)" ;;
esac
exit "$GATE"
