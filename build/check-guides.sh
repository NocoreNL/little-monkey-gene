#!/usr/bin/env bash
# Checks the usage guides of the documentation site against its navigation, each other and the generated API reference.
# Fails when a navigation page under guides/ has no .mdx, when a .mdx under guides/ is not in the navigation, when a
# guide links to /guides/... and no such guide exists, or when a guide links to /api-reference/... and no such page was
# generated (anchors and sentence-ending punctuation are ignored). The last check runs only when the api-reference
# folder exists, that is after a build of docs/api/LittleMonkeyGene.Docs.docsproj.
# The navigation is read from the generated docs.json when it exists, and from docs.template.json otherwise.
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

# The navigation: the generated docs.json when it exists (what is published), docs.template.json otherwise.
navigation="${site}/docs.template.json"
if [[ -f "${site}/docs.json" ]]; then
  navigation="${site}/docs.json"
fi

# Every page named in the navigation under guides/, once.
pages="$(jq -r '.navigation | .. | objects | .pages? // empty | .[] | strings' "$navigation" | grep '^guides/' | sort -u || true)"

# A navigation page without its .mdx.
while IFS= read -r page; do
  [[ -z "$page" ]] && continue
  if [[ ! -f "${site}/${page}.mdx" ]]; then
    fail "${navigation} names ${page}, but ${site}/${page}.mdx does not exist."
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
      fail "${file} is not in the navigation of ${navigation}."
    fi
  done < <(find "${site}/guides" -type f -name '*.mdx' | sort)
fi

# Prints the site-relative links of a guide that start with the given folder (/guides/ or /api-reference/), once
# each, without their anchor and without punctuation that ends a sentence. A link counts only at the start of a line or
# after (, ", ' or white space, so that a URL of another site that contains the folder is not taken for one.
site_links() {
  local file="$1" folder="$2" link
  { grep -oE "(^|[(\"'[:space:]])${folder}[^]()<>\"'[:space:]\`]+" "$file" || true; } | while IFS= read -r link; do
    link="${link#*"${folder}"}"
    link="${folder}${link%%#*}"
    while true; do
      case "$link" in
        *[.,\;:\)/]) link="${link%?}" ;;
        *) break ;;
      esac
    done
    echo "$link"
  done | sort -u
}

# A link to a guide that does not exist.
for file in ${guides[@]+"${guides[@]}"}; do
  while IFS= read -r link; do
    [[ -z "$link" || "$link" == "/guides" ]] && continue
    if [[ ! -f "${site}${link}.mdx" ]]; then
      fail "${file} links to ${link}, but ${site}${link}.mdx does not exist."
    fi
  done < <(site_links "$file" /guides/)
done

# A link to an API reference page that was not generated.
if [[ -d "${site}/api-reference" ]]; then
  for file in ${guides[@]+"${guides[@]}"}; do
    while IFS= read -r link; do
      [[ -z "$link" || "$link" == "/api-reference" ]] && continue
      if [[ ! -f "${site}${link}.mdx" ]]; then
        fail "${file} links to ${link}, but ${site}${link}.mdx does not exist."
      fi
    done < <(site_links "$file" /api-reference/)
  done
else
  echo "${site}/api-reference does not exist; the API reference links are not checked. Build the docs project first."
fi

guide_count=${#guides[@]}
if [[ "$failures" -gt 0 ]]; then
  echo "check-guides: ${failures} problem(s) in ${site}." >&2
  exit 1
fi

echo "check-guides: ${guide_count} guide(s) in ${site} match the navigation, each other and the API reference."
