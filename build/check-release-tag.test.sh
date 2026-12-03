#!/usr/bin/env bash
# Tests for build/check-release-tag.sh. Run from the repository root with origin/main fetched.
set -uo pipefail

on_main="$(git rev-parse origin/main)"
off_main="$(git rev-parse HEAD)"
if git merge-base --is-ancestor "$off_main" origin/main; then
  echo "HEAD is on origin/main; run these tests from a branch with commits not on main" >&2
  exit 2
fi

failures=0
expect() {
  local want="$1"; shift
  if build/check-release-tag.sh "$@" >/dev/null 2>&1; then got=pass; else got=fail; fi
  if [[ "$got" != "$want" ]]; then
    echo "FAIL: check-release-tag.sh $* → $got, expected $want"
    failures=$((failures + 1))
  else
    echo "ok:   check-release-tag.sh $* → $got"
  fi
}

expect pass v0.1.0 0.1.0 "$on_main"
expect pass v1.2.3-rc.1 1.2.3-rc.1 "$on_main"
expect fail v0.1.0 0.1.0 "$off_main"              # tag not on main
expect fail v0.2 0.1.1-alpha.0.7 "$on_main"       # not semver; MinVer ignored it
expect fail v0.2.0.1 0.1.1-alpha.0.7 "$on_main"   # not semver
expect fail v0.2.0 0.1.1-alpha.0.7 "$on_main"     # version does not match the tag

exit "$failures"
