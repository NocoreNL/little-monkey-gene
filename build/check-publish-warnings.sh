#!/usr/bin/env bash
# Fails when a trimmed or Native AOT publish log has a trim or AOT warning (IL2xxx, IL3xxx) in this repository's own
# code. Third-party codes are WarningsNotAsErrors in the sample's project, and that list is per code, so a warning of
# the same code in our code would not fail the publish by itself; this check does, whatever the code.
# EF's generated compiled model (CompiledModels/) is EF's code and is reported, not failed.
# Usage: build/check-publish-warnings.sh <publish log>
set -euo pipefail

log="${1:?usage: check-publish-warnings.sh <publish log>}"

# Distinct diagnostics, without the trailing [project] that MSBuild appends.
diagnostics="$(grep -E '(warning|error) IL[23][0-9]{3}' "$log" | sed -E 's/ \[[^]]*\]$//' | sort -u || true)"
if [[ -z "$diagnostics" ]]; then
  echo "No trim or AOT warnings."
  exit 0
fi

echo "Distinct trim and AOT warnings: $(wc -l <<<"$diagnostics" | tr -d ' ')"
grep -oE '(warning|error) IL[23][0-9]{3}' <<<"$diagnostics" | awk '{print $2}' | sort | uniq -c

# Ours: located in a source file under src/ or samples/, or warned about a LittleMonkeyGene member.
ours="$(grep -E '(/|\\)(src|samples)(/|\\)[^:]*\.cs\(|IL[23][0-9]{3}: LittleMonkeyGene\.' <<<"$diagnostics" || true)"
generated="$(grep -E 'CompiledModels' <<<"$ours" || true)"
ours="$(grep -vE 'CompiledModels' <<<"$ours" || true)"

if [[ -n "$generated" ]]; then
  echo "In EF's generated compiled model (reported, not failed):"
  echo "$generated"
fi

if [[ -n "$ours" ]]; then
  echo "Trim or AOT warnings in LittleMonkeyGene code:" >&2
  echo "$ours" >&2
  exit 1
fi

echo "None in LittleMonkeyGene code."
