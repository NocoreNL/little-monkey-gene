#!/usr/bin/env bash
# Tests for build/test-providers.sh. Run from the repository root. The script under test runs with the bash that runs
# these tests, so `/bin/bash build/test-providers.test.sh` checks it under bash 3.2 too.
set -uo pipefail

script="$PWD/build/test-providers.sh"
tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
log="$tmp/log"

# The script runs in its own working directory, which holds a file that the pattern *ProjectionTests matches, so an
# unquoted expansion in the script would show up as that file's name in the stub's log.
work="$tmp/work"
mkdir "$work"
: > "$work/GlobProjectionTests"

# The stub logs one line per call: the provider, then every argument in brackets, so that a split or globbed argument
# is visible. STUB_FAIL_FOR=provider:code makes it exit with that code for that provider.
cat > "$tmp/dotnet" <<'STUB'
#!/usr/bin/env bash
line="${LMG_TEST_PROVIDER:-unset}"
for arg in "$@"; do line="$line [$arg]"; done
echo "$line" >> "$STUB_LOG"
if [[ -n "${STUB_FAIL_FOR:-}" && "${STUB_FAIL_FOR%%:*}" == "${LMG_TEST_PROVIDER:-}" ]]; then exit "${STUB_FAIL_FOR#*:}"; fi
exit 0
STUB
chmod +x "$tmp/dotnet"
export DOTNET="$tmp/dotnet" STUB_LOG="$log"
base="[test] [--max-parallel-test-modules] [1]"

failures=0
check() {
  local name="$1" cond="$2"
  if [[ "$cond" == yes ]]; then echo "ok:   $name"; else echo "FAIL: $name"; failures=$((failures + 1)); fi
}
has() { if [[ "$2" == *"$1"* ]]; then echo yes; else echo no; fi; }
eq() { if [[ "$1" == "$2" ]]; then echo yes; else echo no; fi; }
run() { : > "$log"; out="$(cd "$work" && "$BASH" "$script" "$@" 2>&1)"; code=$?; calls="$(cat "$log")"; }

# unknown provider
unset STUB_FAIL_FOR
run mysql
check "mysql exits 2" "$(eq "$code" 2)"
check "mysql message" "$(has "unknown provider 'mysql'; use sqlite, sqlserver, postgres or all" "$out")"
check "mysql never runs dotnet" "$(eq "$calls" "")"

# default is all
run
check "default exits 0" "$(eq "$code" 0)"
want="sqlite $base
sqlserver $base
postgres $base"
check "default runs the three providers in order" "$(eq "$calls" "$want")"
check "default prints three passed lines" "$(eq "$(printf '%s\n' "$out" | grep -c ': passed$')" 3)"
check "default prints headers" "$(has "==> sqlserver" "$out")"

# an exported provider is overridden
LMG_TEST_PROVIDER=sqlserver run postgres
check "postgres overrides exported provider" "$(eq "$calls" "postgres $base")"

# a failing provider does not stop the loop
STUB_FAIL_FOR=sqlserver:3 run all
check "failure exits 1" "$(eq "$code" 1)"
want="sqlite $base
sqlserver $base
postgres $base"
check "sqlite runs before and postgres after the failure" "$(eq "$calls" "$want")"
check "summary reports the failure with its exit code" "$(has "sqlserver: FAILED (exit 3)" "$out")"
want="sqlite: passed
sqlserver: FAILED (exit 3)
postgres: passed"
check "summary keeps the provider order" "$(eq "$(printf '%s\n' "$out" | tail -n 3)" "$want")"
unset STUB_FAIL_FOR

# extra arguments
run sqlite -- --filter-class "*ProjectionTests"
check "extra arguments reach dotnet unchanged" "$(eq "$calls" "sqlite $base [--filter-class] [*ProjectionTests]")"
run sqlite -- --filter-class "*ProjectionTests" --filter-method "a b"
check "a pattern is not globbed and a space does not split" \
  "$(eq "$calls" "sqlite $base [--filter-class] [*ProjectionTests] [--filter-method] [a b]")"

# options without -- run on all providers
run --filter-class "*ProjectionTests"
check "option first exits 0" "$(eq "$code" 0)"
want="sqlite $base [--filter-class] [*ProjectionTests]
sqlserver $base [--filter-class] [*ProjectionTests]
postgres $base [--filter-class] [*ProjectionTests]"
check "option first runs all providers with the option" "$(eq "$calls" "$want")"
run -x
check "short option first runs all providers" "$(eq "$(printf '%s\n' "$calls" | grep -c ' \[-x\]$')" 3)"
run -- --filter-class "*ProjectionTests"
check "-- first runs all providers with the option" "$(eq "$calls" "$want")"
run all --filter-class "*ProjectionTests"
check "selection then option without --" "$(eq "$calls" "$want")"
run sqlite postgres
check "unknown word after a selection reaches dotnet" "$(eq "$calls" "sqlite $base [postgres]")"
run filter
check "unknown word without dash still exits 2" "$(eq "$code" 2)"

# the SQL Server image note
note="local runs use the SQL Server 2022 image"
( unset CI; run sqlserver; check "sqlserver without CI prints the image note" "$(has "$note" "$out")" ; echo "$failures" > "$tmp/f1" )
failures=$(cat "$tmp/f1")
CI=true run sqlserver
check "sqlserver with CI prints no image note" "$(eq "$(has "$note" "$out")" no)"
( unset CI; run postgres; check "postgres prints no image note" "$(eq "$(has "$note" "$out")" no)"; echo "$failures" > "$tmp/f1" )
failures=$(cat "$tmp/f1")

exit "$failures"
