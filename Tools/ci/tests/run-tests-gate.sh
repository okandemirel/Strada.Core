#!/usr/bin/env bash
# Proves that run-tests.sh and compile.sh turn every kind of failure into a non-zero exit,
# without a Unity installation: a stand-in `unity` CLI and a stand-in editor executable
# write whichever results file the scenario asks for and exit with whichever code.
#
#   usage: Tools/ci/tests/run-tests-gate.sh
#
# Exits non-zero when any scenario's exit code differs from the expected one.
set -uo pipefail

CI_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
WORK="$(mktemp -d "${TMPDIR:-/tmp}/strada-gate.XXXXXX")"
# Without -e a failed mktemp left WORK empty, and every path below became an absolute one
# at the filesystem root (mkdir -p /proj /bin /fixtures, and the fixtures written there). Stop instead.
if [ -z "$WORK" ] || [ ! -d "$WORK" ]; then
    echo "cannot create a temporary work directory under ${TMPDIR:-/tmp}" >&2
    exit 2
fi
trap 'rm -rf "$WORK"' EXIT

mkdir -p "$WORK/proj" "$WORK/bin" "$WORK/fixtures"

# --- fixtures ------------------------------------------------------------------------------
PASS1='<test-case id="1001" name="Passes" fullname="Strada.Core.Tests.Sample.Passes" result="Passed" />'
xml() { # name total passed failed inconclusive skipped body-xml [root-result] [suite-result]
    cat > "$WORK/fixtures/$1.xml" <<XML
<?xml version="1.0" encoding="utf-8"?>
<test-run id="2" testcasecount="$2" result="${8:-Passed}" total="$2" passed="$3" failed="$4" inconclusive="$5" skipped="$6" asserts="0" duration="1.5">
  <test-suite type="Assembly" name="Strada.Core.Tests.dll" result="${9:-Passed}">
    $7
  </test-suite>
</test-run>
XML
}
xml ok 1 1 0 0 0 "$PASS1"
xml failed 2 1 1 0 0 "$PASS1"'<test-case id="1002" name="Fails" fullname="Strada.Core.Tests.Sample.Fails" result="Failed"><failure><message><![CDATA[expected 1 but was 2]]></message></failure></test-case>' Failed Failed
xml inconclusive 2 1 0 1 0 "$PASS1"'<test-case id="1003" name="Undecided" fullname="Strada.Core.Tests.Sample.Undecided" result="Inconclusive" />'
xml zero 0 0 0 0 0 ''
# A header that claims success over a body that records a failure: the body wins.
xml lyingheader 2 2 0 0 0 "$PASS1"'<test-case id="1004" name="Fails" fullname="Strada.Core.Tests.Sample.Fails" result="Failed" />'
# Every test skipped: nothing was executed, which is the zero-test situation in disguise.
xml allskipped 2 0 0 0 2 '<test-case id="1005" name="Skip" fullname="a.Skip" result="Skipped" /><test-case id="1006" name="Skip2" fullname="a.Skip2" result="Skipped" />'
# A number too large for the shell's integer comparison must not become a pass.
xml huge 1 1 999999999999999999999999999999 0 0 "$PASS1"
# Header says one passed; the body is empty, holds only a skipped case, or a case with no result.
xml emptybody 1 1 0 0 0 ''
xml skippedbody 1 1 0 0 0 '<test-case id="1007" name="Skip" fullname="a.Skip" result="Skipped" />'
xml noresult 1 1 0 0 0 '<test-case id="1008" name="Mystery" fullname="a.Mystery" />'
# A fixture whose OneTimeSetUp threw: the suite is failed, its one case still says Passed.
xml failedsuite 1 1 0 0 0 "$PASS1" Failed Failed
printf '<?xml version="1.0"?>\n<test-run total="1" passed="1" failed="0"' > "$WORK/fixtures/broken.xml"
# Complete opening tag, truncated body: well-formedness is the only thing that catches it.
printf '<?xml version="1.0"?>\n<test-run total="1" passed="1" failed="0" inconclusive="0" skipped="0">\n<test-suite>' > "$WORK/fixtures/truncated.xml"
cat > "$WORK/fixtures/nonnumeric.xml" <<'XML'
<?xml version="1.0"?>
<test-run id="2" total="one" passed="" failed="0" inconclusive="0" skipped="0"><test-suite /></test-run>
XML
cat > "$WORK/fixtures/noroot.xml" <<'XML'
<?xml version="1.0"?>
<results><test-case fullname="x" result="Passed" /></results>
XML
cat > "$WORK/fixtures/wrapped.xml" <<'XML'
<?xml version="1.0"?>
<wrapper><test-run total="1" passed="1" failed="0" inconclusive="0" skipped="0"><test-case fullname="x" result="Passed" /></test-run></wrapper>
XML
cat > "$WORK/fixtures/wrongroot.xml" <<'XML'
<?xml version="1.0"?>
<test-runner total="1" passed="1" failed="0" inconclusive="0" skipped="0"><test-case fullname="x" result="Passed" /></test-runner>
XML
# Valid XML that a regex over double-quoted attributes refused.
cat > "$WORK/fixtures/singlequoted.xml" <<'XML'
<?xml version='1.0'?>
<test-run id='2' total='1' passed='1' failed='0' inconclusive='0' skipped='0' duration='0.5'><test-case fullname='x' result='Passed' /></test-run>
XML

# --- stand-ins ----------------------------------------------------------------------------
# Both read FAKE_EXIT (exit code) and FAKE_XML (fixture to copy to the results path, or
# empty to write nothing) from the environment.
cat > "$WORK/bin/unity" <<'SH'
#!/usr/bin/env bash
out=""
while [ $# -gt 0 ]; do
    case "$1" in --output) out=$2; shift ;; esac
    shift
done
[ -n "${FAKE_XML:-}" ] && [ -n "$out" ] && cp "$FAKE_XML" "$out"
exit "${FAKE_EXIT:-0}"
SH
cat > "$WORK/bin/editor" <<'SH'
#!/usr/bin/env bash
out=""; log=""
while [ $# -gt 0 ]; do
    case "$1" in -testResults) out=$2; shift ;; -logFile) log=$2; shift ;; esac
    shift
done
[ -n "${FAKE_SLEEP:-}" ] && sleep "$FAKE_SLEEP"
[ -n "${FAKE_XML:-}" ] && [ -n "$out" ] && cp "$FAKE_XML" "$out"
[ -n "${FAKE_LOG:-}" ] && [ -n "$log" ] && cp "$FAKE_LOG" "$log"
[ -n "${FAKE_LOG_CHMOD:-}" ] && [ -n "$log" ] && chmod "$FAKE_LOG_CHMOD" "$log"
exit "${FAKE_EXIT:-0}"
SH
chmod +x "$WORK/bin/unity" "$WORK/bin/editor"

printf 'Assets/Foo.cs(12,5): error CS1002: ; expected\nsome other line\n' > "$WORK/fixtures/compile-error.log"
printf 'error CS0006: Metadata file '"'"'Unity.Entities.dll'"'"' could not be found\n' > "$WORK/fixtures/compile-global-error.log"
printf 'Scripts have compiler errors.\n' > "$WORK/fixtures/compile-unity-summary.log"
printf 'Compilation succeeded\n' > "$WORK/fixtures/compile-ok.log"
: > "$WORK/fixtures/compile-empty.log"

# --- runner ---------------------------------------------------------------------------------
fails=0
total=0

expect() { # label expected-exit actual-exit
    total=$((total + 1))
    if [ "$2" -eq "$3" ]; then
        printf '  ok   %-58s exit %s\n' "$1" "$3"
    else
        printf '  FAIL %-58s expected %s, got %s\n' "$1" "$2" "$3"
        fails=$((fails + 1))
    fi
}

run_gate() { # branch fake-exit fixture-or-empty
    local branch=$1 fake_exit=$2 fixture=$3 fx=""
    [ -n "$fixture" ] && fx="$WORK/fixtures/$fixture.xml"
    rm -f "$WORK/test-playmode.xml"
    if [ "$branch" = cli ]; then
        FAKE_EXIT=$fake_exit FAKE_XML=$fx STRADA_UNITY_CLI="$WORK/bin/unity" \
            "$CI_DIR/run-tests.sh" "$WORK/proj" playmode >"$WORK/last.out" 2>&1
    else
        FAKE_EXIT=$fake_exit FAKE_XML=$fx STRADA_UNITY_CLI= UNITY="$WORK/bin/editor" \
            "$CI_DIR/run-tests.sh" "$WORK/proj" playmode >"$WORK/last.out" 2>&1
    fi
    echo $?
}

echo "run-tests.sh gate"
for branch in cli editor; do
    expect "$branch: clean pass"                            0  "$(run_gate $branch 0 ok)"
    expect "$branch: unity exit 23, no results"             23 "$(run_gate $branch 23 '')"
    expect "$branch: unity exit 23, passing results"        23 "$(run_gate $branch 23 ok)"
    expect "$branch: exit 0, results missing"               2  "$(run_gate $branch 0 '')"
    expect "$branch: exit 0, results truncated in the tag"  2  "$(run_gate $branch 0 broken)"
    expect "$branch: exit 0, results truncated in the body" 2  "$(run_gate $branch 0 truncated)"
    expect "$branch: exit 0, counts not numeric"            2  "$(run_gate $branch 0 nonnumeric)"
    expect "$branch: exit 0, count absurdly large"          2  "$(run_gate $branch 0 huge)"
    expect "$branch: exit 0, no test-run root"              2  "$(run_gate $branch 0 noroot)"
    expect "$branch: exit 0, test-run nested in a wrapper"  2  "$(run_gate $branch 0 wrapped)"
    expect "$branch: exit 0, root is test-runner"           2  "$(run_gate $branch 0 wrongroot)"
    expect "$branch: exit 0, zero tests"                    3  "$(run_gate $branch 0 zero)"
    expect "$branch: exit 0, every test skipped"            3  "$(run_gate $branch 0 allskipped)"
    expect "$branch: exit 0, one failed"                    1  "$(run_gate $branch 0 failed)"
    expect "$branch: exit 0, one inconclusive"              1  "$(run_gate $branch 0 inconclusive)"
    expect "$branch: exit 0, header says pass, a case failed" 1 "$(run_gate $branch 0 lyingheader)"
    expect "$branch: exit 0, header says pass, body empty"  2  "$(run_gate $branch 0 emptybody)"
    expect "$branch: exit 0, header says pass, only skipped" 2 "$(run_gate $branch 0 skippedbody)"
    expect "$branch: exit 0, a case with no result"         1  "$(run_gate $branch 0 noresult)"
    expect "$branch: exit 0, suite failed, case passed"     1  "$(run_gate $branch 0 failedsuite)"
    expect "$branch: exit 0, valid single-quoted XML"       0  "$(run_gate $branch 0 singlequoted)"
done

# A stale results file from a previous run must not be reported as this run's.
cp "$WORK/fixtures/ok.xml" "$WORK/test-playmode.xml"
FAKE_EXIT=0 FAKE_XML= STRADA_UNITY_CLI="$WORK/bin/unity" \
    "$CI_DIR/run-tests.sh" "$WORK/proj" playmode >"$WORK/last.out" 2>&1
expect "cli: stale passing results from an earlier run"    2  "$?"

echo "compile.sh gate"
run_compile() { # fake-exit log-fixture-or-empty
    local lg=""
    [ -n "$2" ] && lg="$WORK/fixtures/$2"
    FAKE_EXIT=$1 FAKE_LOG=$lg STRADA_UNITY_CLI= UNITY="$WORK/bin/editor" \
        "$CI_DIR/compile.sh" "$WORK/proj" "$WORK/compile.log" >"$WORK/last.out" 2>&1
    echo $?
}
expect "compile: exit 0, clean log"                         0  "$(run_compile 0 compile-ok.log)"
expect "compile: exit 0, CS1002 in log"                     1  "$(run_compile 0 compile-error.log)"
expect "compile: exit 0, CS0006 without a location"         1  "$(run_compile 0 compile-global-error.log)"
expect "compile: exit 0, Unity's own failure summary"       1  "$(run_compile 0 compile-unity-summary.log)"
expect "compile: exit 1, CS1002 in log"                     1  "$(run_compile 1 compile-error.log)"
expect "compile: exit 7, clean log"                         7  "$(run_compile 7 compile-ok.log)"
expect "compile: exit 0, no log written"                    1  "$(run_compile 0 '')"
expect "compile: exit 0, empty log"                         1  "$(run_compile 0 compile-empty.log)"
# A log the editor wrote but that cannot be read proves nothing: grep exits 2, and that
# must be a gate failure (2), not "no compiler errors". Skipped as root, who reads anything.
if [ "$(id -u)" -ne 0 ]; then
    FAKE_EXIT=0 FAKE_LOG="$WORK/fixtures/compile-ok.log" FAKE_LOG_CHMOD=000 STRADA_UNITY_CLI= UNITY="$WORK/bin/editor" \
        "$CI_DIR/compile.sh" "$WORK/proj" "$WORK/compile.log" >"$WORK/last.out" 2>&1
    rc=$?
    chmod 644 "$WORK/compile.log" 2>/dev/null
    expect "compile: exit 0, log written but unreadable"    2  "$rc"
fi
# Root or suite result other than Passed (e.g. Inconclusive) with a clean body is not a pass.
xml rootinconclusive 1 1 0 0 0 "$PASS1" Inconclusive Passed
xml suiteinconclusive 1 1 0 0 0 "$PASS1" Passed Inconclusive
xml badskipped 1 1 0 0 x "$PASS1"
# Header claims skipped tests the body does not hold.
xml lyingskipped 1 1 0 0 999 "$PASS1"
# An editor that never finishes is killed by the watchdog and reported as 124.
FAKE_EXIT=0 FAKE_XML="$WORK/fixtures/ok.xml" FAKE_SLEEP=30 STRADA_TEST_TIMEOUT=2 STRADA_UNITY_CLI= UNITY="$WORK/bin/editor" \
    "$CI_DIR/run-tests.sh" "$WORK/proj" playmode >"$WORK/last.out" 2>&1
expect "editor: hung editor is killed by the watchdog"      124 "$?"
expect "cli: exit 0, root result Inconclusive"              1  "$(run_gate cli 0 rootinconclusive)"
expect "cli: exit 0, suite result Inconclusive"             1  "$(run_gate cli 0 suiteinconclusive)"
expect "cli: exit 0, skipped count not numeric"             2  "$(run_gate cli 0 badskipped)"
expect "cli: exit 0, skipped count not in the body"         2  "$(run_gate cli 0 lyingskipped)"

echo
if [ "$fails" -eq 0 ]; then
    echo "gate tests: $total passed"
    exit 0
fi
echo "gate tests: $fails of $total FAILED"
exit 1
