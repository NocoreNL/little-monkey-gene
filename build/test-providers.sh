#!/usr/bin/env bash
# Runs the test suite on SQLite, SQL Server and PostgreSQL, one after another, and prints a summary.
# Usage: build/test-providers.sh [sqlite|sqlserver|postgres|all] [-- <extra dotnet test arguments>]
# A first argument that starts with - is an extra dotnet test argument, with the selection all.
# The DOTNET environment variable overrides the dotnet command.
# Exit: 0 all passed, 1 any failed, 2 unknown provider.
set -uo pipefail

dotnet_cmd="${DOTNET:-dotnet}"
selection="all"
if [[ $# -gt 0 && "$1" != -* ]]; then
  selection="$1"
  shift
fi
if [[ $# -gt 0 && "$1" == "--" ]]; then
  shift
fi
# Whatever remains is passed to dotnet test unchanged.

case "$selection" in
  all) providers="sqlite sqlserver postgres" ;;
  sqlite|sqlserver|postgres) providers="$selection" ;;
  *)
    echo "unknown provider '${selection}'; use sqlite, sqlserver, postgres or all" >&2
    exit 2
    ;;
esac

summary=""
failed=0
for provider in $providers; do
  echo "==> ${provider}"
  if [[ "$provider" == "sqlserver" && -z "${CI:-}" ]]; then
    echo "note: local runs use the SQL Server 2022 image because 2025 does not run under Rosetta on Apple Silicon (CI uses 2025)."
  fi
  LMG_TEST_PROVIDER="$provider" "$dotnet_cmd" test --max-parallel-test-modules 1 ${1+"$@"}
  code=$?
  if [[ $code -eq 0 ]]; then
    summary="${summary}${provider}: passed"$'\n'
  else
    summary="${summary}${provider}: FAILED (exit ${code})"$'\n'
    failed=1
  fi
done

echo
printf '%s' "$summary"
exit "$failed"
