#!/usr/bin/env bash
# Tests for build/test-providers.sh. Run from the repository root.
set -uo pipefail

tmp="$(mktemp -d)"
trap 'rm -rf "$tmp"' EXIT
log="$tmp/log"

cat > "$tmp/dotnet" <<'STUB'
#!/usr/bin/env bash
echo "${LMG_TEST_PROVIDER:-unset} $*" >> "$STUB_LOG"
if [[ "${STUB_FAIL_FOR:-}" == "${LMG_TEST_PROVIDER:-}" ]]; then exit 1; fi
exit 0
STUB
chmod +x "$tmp/dotnet"
export DOTNET="$tmp/dotnet" STUB_LOG="$log"

failures=0
check() {
  local name="$1" cond="$2"
  if [[ "$cond" == yes ]]; then echo "ok:   $name"; else echo "FAIL: $name"; failures=$((failures + 1)); fi
}
has() { if [[ "$2" == *"$1"* ]]; then echo yes; else echo no; fi; }
eq() { if [[ "$1" == "$2" ]]; then echo yes; else echo no; fi; }
run() { : > "$log"; out="$(build/test-providers.sh "$@" 2>&1)"; code=$?; calls="$(cat "$log")"; }

# unknown provider
unset STUB_FAIL_FOR
run mysql
check "mysql exits 2" "$(eq "$code" 2)"
check "mysql message" "$(has "unknown provider 'mysql'; use sqlite, sqlserver, postgres or all" "$out")"
check "mysql never runs dotnet" "$(eq "$calls" "")"

# default is all
run
check "default exits 0" "$(eq "$code" 0)"
want="sqlite test --max-parallel-test-modules 1
sqlserver test --max-parallel-test-modules 1
postgres test --max-parallel-test-modules 1"
check "default runs the three providers in order" "$(eq "$calls" "$want")"
check "default prints three passed lines" "$(eq "$(printf '%s\n' "$out" | grep -c ': passed$')" 3)"
check "default prints headers" "$(has "==> sqlserver" "$out")"

# an exported provider is overridden
LMG_TEST_PROVIDER=sqlserver run postgres
check "postgres overrides exported provider" "$(eq "$calls" "postgres test --max-parallel-test-modules 1")"

# a failing provider does not stop the loop
STUB_FAIL_FOR=sqlserver run all
check "failure exits 1" "$(eq "$code" 1)"
check "postgres still runs after failure" "$(has "postgres test" "$calls")"
check "summary reports the failure" "$(has "sqlserver: FAILED (exit 1)" "$out")"
check "summary reports the others" "$(has "postgres: passed" "$out")"
unset STUB_FAIL_FOR

# extra arguments
run sqlite -- --filter-class "*ProjectionTests"
check "extra arguments reach dotnet unchanged" "$(eq "$calls" "sqlite test --max-parallel-test-modules 1 --filter-class *ProjectionTests")"

# options without -- run on all providers
run --filter-class "*ProjectionTests"
check "option first exits 0" "$(eq "$code" 0)"
want="sqlite test --max-parallel-test-modules 1 --filter-class *ProjectionTests
sqlserver test --max-parallel-test-modules 1 --filter-class *ProjectionTests
postgres test --max-parallel-test-modules 1 --filter-class *ProjectionTests"
check "option first runs all providers with the option" "$(eq "$calls" "$want")"
run -x
check "short option first runs all providers" "$(eq "$(printf '%s\n' "$calls" | grep -c ' -x$')" 3)"
run -- --filter-class "*ProjectionTests"
check "-- first runs all providers with the option" "$(eq "$calls" "$want")"
run all --filter-class "*ProjectionTests"
check "selection then option without --" "$(eq "$calls" "$want")"
run sqlite postgres
check "unknown word after a selection reaches dotnet" "$(eq "$calls" "sqlite test --max-parallel-test-modules 1 postgres")"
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
