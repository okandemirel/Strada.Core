#!/usr/bin/env bash
# Proves bench-compare.sh's verdicts without Unity, from stand-in editor logs.
#
#   usage: Tools/ci/tests/bench-compare-gate.sh
set -uo pipefail
CI_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/strada-bench-gate.XXXXXX")"
# Without -e a failed mktemp left WORK empty, and every path below became an absolute one
# at the filesystem root (mkdir -p /proj /bin /fixtures, and the fixtures written there). Stop instead.
if [ -z "$WORK" ] || [ ! -d "$WORK" ]; then
    echo "cannot create a temporary work directory under ${TMPDIR:-/tmp}" >&2
    exit 2
fi
trap 'rm -rf "$WORK"' EXIT
export STRADA_BENCH_MACHINE="gate-machine"

log() { # name lines...
    local f="$WORK/$1.log"; shift
    printf '%s\n' "Unity log noise" "$@" "[Bench] not a result line" > "$f"
}
log base  "[Bench] DI.Resolve: median 1.000 ms (min 0.9, max 1.2, n=7)" \
          "[Bench] ECS.ForEach/query: median 4.000 ms (min 3.9, max 4.4, n=7)" \
          "[Bench] Tiny: median 0.001 ms (min 0.001, max 0.002, n=7)"
log same  "[Bench] DI.Resolve: median 1.100 ms (min 1.0, max 1.2, n=7)" \
          "[Bench] ECS.ForEach/query: median 3.500 ms (min 3.4, max 3.9, n=7)" \
          "[Bench] Tiny: median 0.009 ms (min 0.001, max 0.002, n=7)"
log slow  "[Bench] DI.Resolve: median 1.300 ms (min 1.2, max 1.4, n=7)" \
          "[Bench] ECS.ForEach/query: median 4.000 ms (min 3.9, max 4.4, n=7)"
log empty
log newonly "[Bench] DI.Resolve: median 1.000 ms (min 0.9, max 1.2, n=7)" \
            "[Bench] Brand.New: median 9.000 ms (min 9, max 9, n=7)"

fail=0
expect() { # description expected-exit command...
    local desc=$1 want=$2; shift 2
    "$@" > "$WORK/out.txt" 2>&1
    local got=$?
    if [ "$got" -eq "$want" ]; then printf '  ok   %-60s exit %s\n' "$desc" "$got"
    else printf '  FAIL %-60s exit %s, expected %s\n' "$desc" "$got" "$want"; sed 's/^/       /' "$WORK/out.txt"; fail=1; fi
}

expect "record a baseline"                          0 "$CI_DIR/bench-compare.sh" --record "$WORK/base.log" "$WORK/baseline.tsv"
expect "same machine, within tolerance"             0 "$CI_DIR/bench-compare.sh" "$WORK/same.log" "$WORK/baseline.tsv"
expect "same machine, 1.3x slower than baseline"    1 "$CI_DIR/bench-compare.sh" "$WORK/slow.log" "$WORK/baseline.tsv"
expect "1.3x passes a 1.5x tolerance"               0 env STRADA_BENCH_TOLERANCE=1.5 "$CI_DIR/bench-compare.sh" "$WORK/slow.log" "$WORK/baseline.tsv"
expect "a log with no [Bench] lines"                2 "$CI_DIR/bench-compare.sh" "$WORK/empty.log" "$WORK/baseline.tsv"
expect "missing log"                                2 "$CI_DIR/bench-compare.sh" "$WORK/nope.log" "$WORK/baseline.tsv"
expect "missing baseline"                           2 "$CI_DIR/bench-compare.sh" "$WORK/same.log" "$WORK/nope.tsv"
expect "a label without a baseline is not a failure" 0 "$CI_DIR/bench-compare.sh" "$WORK/newonly.log" "$WORK/baseline.tsv"
expect "another machine: not compared"              3 env STRADA_BENCH_MACHINE=other "$CI_DIR/bench-compare.sh" "$WORK/slow.log" "$WORK/baseline.tsv"
expect "recording an empty log refuses"             2 "$CI_DIR/bench-compare.sh" --record "$WORK/empty.log" "$WORK/empty.tsv"

[ "$fail" -eq 0 ] && echo "bench-compare gate: all scenarios passed"
exit "$fail"
