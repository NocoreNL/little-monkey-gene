#!/usr/bin/env bash
# Fails unless a release tag may be built, signed and published.
# Usage: build/check-release-tag.sh <tag> <package-version> <commit>
#   - the tag is vMAJOR.MINOR.PATCH with an optional pre-release suffix (MinVer ignores anything else);
#   - the package version MinVer computed equals the tag without the "v";
#   - the commit is on origin/main.
set -euo pipefail

tag="${1:?usage: check-release-tag.sh <tag> <package-version> <commit>}"
version="${2:?usage: check-release-tag.sh <tag> <package-version> <commit>}"
commit="${3:?usage: check-release-tag.sh <tag> <package-version> <commit>}"

if ! [[ "$tag" =~ ^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)(-[0-9A-Za-z.-]+)?$ ]]; then
  echo "::error::Tag ${tag} is not vMAJOR.MINOR.PATCH[-prerelease]; MinVer would ignore it."
  exit 1
fi

if [[ "$version" != "${tag#v}" ]]; then
  echo "::error::Package version ${version} does not match tag ${tag}."
  exit 1
fi

if ! git merge-base --is-ancestor "$commit" origin/main; then
  echo "::error::Tag ${tag} points at ${commit}, which is not on main."
  exit 1
fi

echo "Release tag ${tag} ok: version ${version}, commit ${commit} is on main."
