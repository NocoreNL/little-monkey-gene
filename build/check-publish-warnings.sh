#!/usr/bin/env bash
# Fails when a trimmed or Native AOT publish log has a trim or AOT warning (IL2xxx, IL3xxx) that is not known to be
# third-party. Third-party codes are WarningsNotAsErrors in the sample's project, and that list is per code, so a
# warning of the same code in our code would not fail the publish by itself; this check does, whatever the code.
#
# The check fails closed: a warning is third-party only when it has no location in this repository and the member it
# is about lies in one of the third-party namespaces below. Anything else (a location under src/ or samples/, a
# LittleMonkeyGene member, a top-level Program, a namespace nobody listed) fails the job.
# EF's generated compiled model (CompiledModels/) is EF's code and is reported, not failed.
# Usage: build/check-publish-warnings.sh <publish log>
set -euo pipefail

log="${1:?usage: check-publish-warnings.sh <publish log>}"

# The namespaces whose trim and AOT warnings are accepted (see docs/spike-1-findings.md and docs/spike-2-findings.md,
# "Final warning baselines"). EF's shared helpers live in System.Reflection.*, System.SharedTypeExtensions and an
# EF-owned type in Microsoft.Extensions.DependencyInjection. Hot Chocolate includes GreenDonut, its DataLoader library;
# ChilliCream.Nitro (the IDE middleware Hot Chocolate's ASP.NET Core package depends on) and Yarp (which Nitro pulls in)
# raise none today and are listed because they ship with Hot Chocolate.
third_party='^(Microsoft\.EntityFrameworkCore|Microsoft\.Data\.Sqlite|SQLitePCL|Microsoft\.OData|Microsoft\.Spatial|Microsoft\.Extensions\.DependencyModel|Microsoft\.Extensions\.DependencyInjection\.EntityFrameworkServiceCollectionExtensions|System\.Reflection\.|System\.SharedTypeExtensions|HotChocolate\.|GreenDonut\.|ChilliCream\.Nitro\.|Yarp\.)'

# Distinct diagnostics, without the trailing [project] that MSBuild appends.
diagnostics="$(grep -E '(warning|error) IL[23][0-9]{3}' "$log" | sed -E 's/ \[[^]]*\]$//' | sort -u || true)"
if [[ -z "$diagnostics" ]]; then
  echo "No trim or AOT warnings."
  exit 0
fi

echo "Distinct trim and AOT warnings: $(wc -l <<<"$diagnostics" | tr -d ' ')"
grep -oE '(warning|error) IL[23][0-9]{3}' <<<"$diagnostics" | awk '{print $2}' | sort | uniq -c

generated=""
ours=""
while IFS= read -r line; do
  if grep -qE 'CompiledModels' <<<"$line"; then
    generated+="${line}"$'\n'
  elif grep -qE '(/|\\)(src|samples)(/|\\)[^:]*\.cs\(' <<<"$line"; then
    ours+="${line}"$'\n'
  else
    # The member the warning is about follows the code: "IL2026: Some.Namespace.Type.Member(...): ...".
    member="$(sed -E 's/.*(warning|error) IL[23][0-9]{3}: //' <<<"$line")"
    if ! grep -qE "$third_party" <<<"$member"; then
      ours+="${line}"$'\n'
    fi
  fi
done <<<"$diagnostics"

if [[ -n "$generated" ]]; then
  echo "In EF's generated compiled model (reported, not failed):"
  printf '%s' "$generated"
fi

if [[ -n "$ours" ]]; then
  echo "Trim or AOT warnings not known to be third-party:" >&2
  printf '%s' "$ours" >&2
  exit 1
fi

echo "None outside the accepted third-party namespaces."
