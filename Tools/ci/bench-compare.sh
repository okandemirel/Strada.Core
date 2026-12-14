#!/usr/bin/env bash
# Compares the benchmark medians in a Unity log with a committed baseline (M09-01).
#
#   usage: bench-compare.sh <unity-log> <baseline.tsv>            compare
#          bench-compare.sh --record <unity-log> <baseline.tsv>   write the baseline
#
# Every in-package timing test measures through Bench.Measure (Tests/Runtime/Performance/
# Bench.cs), which logs "[Bench] <label>: median <ms> ms ...". This reads those lines.
#
# A LOCAL TOOL, NOT A CI GATE. Wall-clock medians are comparable only on the machine that
# recorded them, under the same load; GitHub-hosted runners vary 20-50 % on identical code
# (see .github/workflows/ci.yml). So the baseline names the machine it was recorded on, and
# a log from any other machine is not compared (exit 3). Run the Performance categories
# twice before believing a regression.
#
#   STRADA_BENCH_TOLERANCE  allowed slowdown factor, default 1.25 (25 %)
#   STRADA_BENCH_FLOOR_MS   baseline medians below this are listed but not judged; timer
#                           resolution and scheduling dominate them. Default 0.05
#   STRADA_BENCH_MACHINE    overrides the machine key (OS, architecture, CPU model)
#
# Exit: 0 within tolerance (or recorded), 1 a label regressed past the tolerance,
#       2 missing/unreadable input or no [Bench] lines, 3 baseline from another machine.
set -uo pipefail

machine_key() {
    if [ -n "${STRADA_BENCH_MACHINE:-}" ]; then echo "$STRADA_BENCH_MACHINE"; return; fi
    local cpu
    cpu=$(sysctl -n machdep.cpu.brand_string 2>/dev/null || grep -m1 'model name' /proc/cpuinfo 2>/dev/null | cut -d: -f2-)
    echo "$(uname -s) $(uname -m) $(echo "$cpu" | sed 's/^ *//')"
}

# Prints "label<TAB>median" for every [Bench] line; the last line wins for a repeated label.
medians() {
    sed -nE 's/^.*\[Bench\] (.+): median ([0-9]+(\.[0-9]+)?) ms.*$/\1	\2/p' "$1" |
        awk -F'\t' '{ v[$1] = $2; if (!($1 in seen)) { seen[$1] = 1; order[++n] = $1 } }
                    END { for (i = 1; i <= n; i++) print order[i] "\t" v[order[i]] }'
}

RECORD=0
if [ "${1:-}" = "--record" ]; then RECORD=1; shift; fi
LOG=${1:?unity log required}
BASE=${2:?baseline file required}
TOL=${STRADA_BENCH_TOLERANCE:-1.25}
FLOOR=${STRADA_BENCH_FLOOR_MS:-0.05}

[ -r "$LOG" ] || { echo "cannot read the log ($LOG)"; exit 2; }
CURRENT=$(medians "$LOG")
[ -n "$CURRENT" ] || { echo "no [Bench] lines in $LOG; nothing was measured"; exit 2; }
KEY=$(machine_key)

if [ "$RECORD" -eq 1 ]; then
    { echo "# machine: $KEY"
      echo "# recorded: $(date -u +%Y-%m-%dT%H:%M:%SZ) from $(basename "$LOG")"
      echo "# label<TAB>median ms"
      printf '%s\n' "$CURRENT"; } > "$BASE" || { echo "cannot write $BASE"; exit 2; }
    echo "recorded $(printf '%s\n' "$CURRENT" | wc -l | tr -d ' ') medians for '$KEY' in $BASE"
    exit 0
fi

[ -r "$BASE" ] || { echo "cannot read the baseline ($BASE)"; exit 2; }
BASE_KEY=$(sed -n 's/^# machine: //p' "$BASE" | head -1)
if [ "$BASE_KEY" != "$KEY" ]; then
    echo "baseline was recorded on '$BASE_KEY'; this machine is '$KEY'. Not compared."
    exit 3
fi

printf '%s\n' "$CURRENT" | awk -F'\t' -v tol="$TOL" -v floor="$FLOOR" -v base="$BASE" '
    BEGIN { while ((getline line < base) > 0) { if (line ~ /^#/ || line == "") continue; split(line, p, "\t"); b[p[1]] = p[2] } }
    {
        if (!($1 in b)) { printf "  new   %-60s %10.3f ms (no baseline)\n", $1, $2; next }
        ratio = (b[$1] > 0) ? $2 / b[$1] : 0
        if (b[$1] < floor) { printf "  small %-60s %10.3f ms vs %.3f (below %.3f ms, not judged)\n", $1, $2, b[$1], floor; next }
        if (ratio > tol) { printf "  SLOW  %-60s %10.3f ms vs %.3f (%.2fx > %.2fx)\n", $1, $2, b[$1], ratio, tol; bad++ }
        else printf "  ok    %-60s %10.3f ms vs %.3f (%.2fx)\n", $1, $2, b[$1], ratio
    }
    END { if (bad > 0) { printf "%d benchmark(s) slower than %.2fx the baseline\n", bad, tol; exit 1 } print "within " tol "x of the baseline" }'
