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
rm -f "$OUT" "$LOG"
if [ -e "$OUT" ]; then
    echo "cannot remove the previous results file ($OUT); refusing to run" >&2
    exit 2
fi

# The CLI wants EditMode/PlayMode; this script's own argument is lowercase.
case "$MODE" in
        editmode) CLI_MODE=EditMode ;;
        playmode) CLI_MODE=PlayMode ;;
        # A player platform (StandaloneLinux64, StandaloneOSX, Android, ...): the test
        # framework builds a player and runs the playmode tests inside it. The Unity CLI's
        # --mode knows only the two editor modes, so this goes through batchmode below.
        Standalone*|Android|iOS|WebGL) CLI_MODE="" ;;
        *)        echo "unknown mode '$MODE' (expected editmode, playmode or a player platform such as StandaloneLinux64)" >&2; exit 2 ;;
esac

# The CLI drives only the two editor modes; a player platform always goes through batchmode.
if [ -n "$UNITY_CLI" ] && [ -n "$CLI_MODE" ]; then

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
    # The CLI branch has --timeout; this branch needs its own watchdog. A test that deadlocks
    # the main thread left the editor alive at 0% CPU for good, and the run never reported.
    "$UNITY_EDITOR" -batchmode -nographics -silent-crashes -accept-apiupdate \
      -projectPath "$PROJ" -runTests -testPlatform "$MODE" \
      -testResults "$OUT" -logFile "$LOG" "$@" >/dev/null 2>&1 &
    UNITY_PID=$!
    waited=0
    while kill -0 "$UNITY_PID" 2>/dev/null; do
        if [ "$waited" -ge "$STRADA_TEST_TIMEOUT" ]; then
            echo "unity did not finish within ${STRADA_TEST_TIMEOUT}s; killing pid $UNITY_PID"
            kill "$UNITY_PID" 2>/dev/null
            sleep 2
            kill -9 "$UNITY_PID" 2>/dev/null
            break
        fi
        sleep 1
        waited=$((waited + 1))
    done
    wait "$UNITY_PID"
    UNITY_EXIT=$?
    if [ "$waited" -ge "$STRADA_TEST_TIMEOUT" ]; then UNITY_EXIT=124; fi
    echo "unity exit: $UNITY_EXIT"
fi

# --- results summary and gate ----------------------------------------------------------------
# The NUnit XML is read with a real parser (xmllint, from libxml2: present on macOS and on
# GitHub's Ubuntu runners; `apt-get install libxml2-utils` elsewhere). A regex over the text
# accepted a truncated file whose opening tag happened to be complete, a <test-run> nested
# inside another root, and a <test-runner> element, and refused valid single-quoted
# attributes; a summary that cannot parse the file must refuse rather than guess, so a
# missing xmllint is itself a failure. python3 is not used: macOS gates it behind the Xcode
# licence, and a summary that cannot run must not turn into a pass.

# 1-9 digits: anything longer overflows the shell's integer comparison into a false verdict.
is_count() { [[ "$1" =~ ^[0-9]{1,9}$ ]]; }

# Sets GATE to the verdict for the results file. Prints the summary.
summarize_results() {
    local xml=$1 root total passed failed skipped inconclusive duration badcases
    if [ ! -f "$xml" ]; then
        echo "results: file missing ($xml)"
        GATE=2; return
    fi
    if ! command -v xmllint >/dev/null 2>&1; then
        echo "results: xmllint is required to read $xml (install libxml2-utils); refusing to guess"
        GATE=2; return
    fi
    if ! xmllint --noout "$xml" 2>/dev/null; then
        echo "results: not well-formed XML ($xml)"
        GATE=2; return
    fi
    root=$(xmllint --xpath 'name(/*)' "$xml" 2>/dev/null)
    if [ "$root" != "test-run" ]; then
        echo "results: root element is <${root:-?}>, expected <test-run> ($xml)"
        GATE=2; return
    fi
    # An attribute read that fails is a parse failure, never an empty value.
    attr() { xmllint --xpath "string(/test-run/@$1)" "$xml" 2>/dev/null || { echo "results: could not read test-run @$1 ($xml)"; GATE=2; return 1; }; }
    total=$(attr total) || return
    passed=$(attr passed) || return
    failed=$(attr failed) || return
    skipped=$(attr skipped) || return
    inconclusive=$(attr inconclusive) || return
    duration=$(attr duration) || return
    for v in "$total" "$passed" "$failed" "$inconclusive"; do
        if ! is_count "$v"; then
            echo "results: test-run counts are missing or not plausible numbers (total='$total' passed='$passed' failed='$failed' inconclusive='$inconclusive')"
            GATE=2; return
        fi
    done
    # skipped may be absent (older NUnit shapes) but, when present, must be a number too.
    if [ -n "$skipped" ] && ! is_count "$skipped"; then
        echo "results: test-run skipped count is not a plausible number ('$skipped')"
        GATE=2; return
    fi
    skipped=${skipped:-0}
    # The header is what the runner summarised; the test-case elements are what happened.
    # Count the body and hold the two to each other: a header claiming a pass over an empty
    # body, over a failed case, or over cases with no result at all is not a pass. An XPath
    # that cannot be evaluated is a parse failure, not zero.
    count() {
        local n
        n=$(xmllint --xpath "count($1)" "$xml" 2>/dev/null) || return 1
        n=${n%%.*}
        is_count "$n" || return 1
        printf '%s' "$n"
    }
    local bodytotal bodypassed bodyskipped badsuites rootresult
    bodytotal=$(count "//test-case") || { echo "results: could not count test cases ($xml)"; GATE=2; return; }
    bodypassed=$(count "//test-case[@result='Passed']") || { echo "results: could not count passed cases ($xml)"; GATE=2; return; }
    bodyskipped=$(count "//test-case[@result='Skipped']") || { echo "results: could not count skipped cases ($xml)"; GATE=2; return; }
    badcases=$(count "//test-case[not(@result='Passed') and not(@result='Skipped')]") || { echo "results: could not count failed cases ($xml)"; GATE=2; return; }
    # A suite that is anything but Passed or Skipped (Failed, Error, Inconclusive, Warning)
    # did not pass, whatever its cases say.
    badsuites=$(count "//test-suite[@result and not(@result='Passed') and not(@result='Skipped')]") || { echo "results: could not count suites ($xml)"; GATE=2; return; }
    rootresult=$(attr result) || return
    echo "total=$total passed=$passed failed=$failed skipped=$skipped inconclusive=$inconclusive duration=${duration:-?}s"
    # A recorded failure is reported as a failure whatever the header says about it.
    if [ "$badcases" -gt 0 ]; then
        xmllint --xpath "//test-case[not(@result='Passed') and not(@result='Skipped')]/@fullname" "$xml" 2>/dev/null \
            | sed -E 's/^ *fullname="([^"]*)"/FAIL \1/'
        echo
        GATE=1; return
    fi
    if [ "$bodytotal" -ne "$total" ] || [ "$bodypassed" -ne "$passed" ] || [ "$bodyskipped" -ne "$skipped" ]; then
        echo "results: header and body disagree (header total=$total passed=$passed skipped=$skipped; body has $bodytotal cases, $bodypassed passed, $bodyskipped skipped)"
        GATE=2; return
    fi
    if [ "$total" -eq 0 ]; then
        echo "results: zero tests ran — the host project is missing 'testables' or the platform filter found nothing"
        GATE=3; return
    fi
    if [ "$passed" -eq 0 ] && [ "$failed" -eq 0 ] && [ "$inconclusive" -eq 0 ]; then
        echo "results: no test was executed (all $total skipped)"
        GATE=3; return
    fi
    if [ "$failed" -gt 0 ] || [ "$inconclusive" -gt 0 ] || [ "$badcases" -gt 0 ]; then
        GATE=1; return
    fi
    # A fixture whose OneTimeSetUp threw fails as a suite while every case it holds
    # reports nothing; the root carries the same verdict. And the run's own result, when
    # it states one, has to be Passed: Inconclusive, Warning or anything else is not.
    if [ "$badsuites" -gt 0 ]; then
        echo "results: a test suite did not pass although every case did"
        GATE=1; return
    fi
    if [ -n "$rootresult" ] && [ "$rootresult" != "Passed" ]; then
        echo "results: the run's result is '$rootresult', not Passed"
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
