#!/usr/bin/env bash
# Checks the usage guides of the documentation site against its navigation and the generated API reference. Fails when
# a navigation page under guides/ has no .mdx, when a .mdx under guides/ is not in the navigation, or when a guide links
# to /api-reference/... and no such page was generated (anchors are ignored). The last check runs only when the
# api-reference folder exists, that is after a build of docs/api/LittleMonkeyGene.Docs.docsproj.
# The navigation is read from docs.template.json and, when it exists, from the generated docs.json.
# Usage: build/check-guides.sh [site-dir]   (site-dir defaults to docs/api)
# Needs bash 3.2 or later, jq and grep; runs on macOS and Linux.
set -euo pipefail

site="${1:-docs/api}"
site="${site%/}"
failures=0

fail() {
  echo "$1" >&2
  failures=$((failures + 1))
}

if [[ ! -f "${site}/docs.template.json" ]]; then
  echo "${site}/docs.template.json does not exist; pass the site directory." >&2
  exit 2
fi

# Every page named in a navigation file under guides/, once.
navigation_pages() {
  local file
  for file in "${site}/docs.template.json" "${site}/docs.json"; do
    if [[ -f "$file" ]]; then
      jq -r '.navigation | .. | objects | .pages? // empty | .[] | strings' "$file"
    fi
  done | grep '^guides/' | sort -u || true
}

pages="$(navigation_pages)"

# A navigation page without its .mdx.
while IFS= read -r page; do
  [[ -z "$page" ]] && continue
  if [[ ! -f "${site}/${page}.mdx" ]]; then
    fail "The navigation names ${page}, but ${site}/${page}.mdx does not exist."
  fi
done <<< "$pages"

# A guide that is not in the navigation.
guides=()
if [[ -d "${site}/guides" ]]; then
  while IFS= read -r file; do
    guides+=("$file")
    page="${file#"${site}/"}"
    page="${page%.mdx}"
    if ! grep -qxF "$page" <<< "$pages"; then
      fail "${file} is not in the navigation of ${site}/docs.template.json."
    fi
  done < <(find "${site}/guides" -type f -name '*.mdx' | sort)
fi

# A link to an API reference page that was not generated.
if [[ -d "${site}/api-reference" ]]; then
  for file in ${guides[@]+"${guides[@]}"}; do
    while IFS= read -r link; do
      [[ -z "$link" ]] && continue
      target="${link%%#*}"
      target="${target%/}"
      if [[ ! -f "${site}${target}.mdx" ]]; then
        fail "${file} links to ${link}, but ${site}${target}.mdx does not exist."
      fi
    done < <(grep -oE '/api-reference/[^]()<>"'"'"'[:space:]`]+' "$file" | sort -u || true)
  done
else
  echo "${site}/api-reference does not exist; the API reference links are not checked. Build the docs project first."
fi

guide_count=${#guides[@]}
if [[ "$failures" -gt 0 ]]; then
  echo "check-guides: ${failures} problem(s) in ${site}." >&2
  exit 1
fi

echo "check-guides: ${guide_count} guide(s) in ${site} match the navigation and the API reference."
