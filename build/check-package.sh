#!/usr/bin/env bash
# Checks the layout of a LittleMonkeyGene.Core package. Usage: build/check-package.sh <path-to.nupkg>
set -euo pipefail

package="${1:?usage: check-package.sh <nupkg>}"
listing="$(unzip -Z1 "$package")"
nuspec="$(unzip -p "$package" '*.nuspec')"
failed=0

require_file() {
  if ! grep -qx "$1" <<<"$listing"; then
    echo "missing in package: $1" >&2
    failed=1
  fi
}

require_file 'lib/net11.0/LittleMonkeyGene.Core.dll'
require_file 'lib/net11.0/LittleMonkeyGene.Core.xml'
require_file 'analyzers/dotnet/cs/LittleMonkeyGene.Generators.dll'
require_file 'README.md'

if grep -q '^lib/.*LittleMonkeyGene\.Generators\.dll$' <<<"$listing"; then
  echo "generator must not be under lib/" >&2
  failed=1
fi

if ! grep -q '<license type="expression">MIT</license>' <<<"$nuspec"; then
  echo "nuspec: MIT license expression missing" >&2
  failed=1
fi

if ! grep -Eq '<repository [^>]*commit="[0-9a-f]{40}"' <<<"$nuspec"; then
  echo "nuspec: repository commit missing" >&2
  failed=1
fi

if grep -q 'id="LittleMonkeyGene.Generators"' <<<"$nuspec"; then
  echo "nuspec: must not depend on LittleMonkeyGene.Generators" >&2
  failed=1
fi

if [[ "$failed" -ne 0 ]]; then
  exit 1
fi

echo "package layout ok: $package"
