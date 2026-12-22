#!/usr/bin/env bash
# Checks the layout of a LittleMonkeyGene package. Usage: build/check-package.sh <path-to.nupkg> [core|odata|graphql]
set -euo pipefail

package="${1:?usage: check-package.sh <nupkg> [core|odata|graphql]}"
kind="${2:-core}"
listing="$(unzip -Z1 "$package")"
nuspec="$(unzip -p "$package" '*.nuspec')"
failed=0

require_file() {
  if ! grep -qx "$1" <<<"$listing"; then
    echo "missing in package: $1" >&2
    failed=1
  fi
}

case "$kind" in
  core)
    require_file 'lib/net11.0/LittleMonkeyGene.Core.dll'
    require_file 'lib/net11.0/LittleMonkeyGene.Core.xml'
    require_file 'analyzers/dotnet/cs/LittleMonkeyGene.Generators.dll'
    generator='LittleMonkeyGene\.Generators\.dll'
    ;;
  odata)
    require_file 'lib/net11.0/LittleMonkeyGene.OData.dll'
    require_file 'lib/net11.0/LittleMonkeyGene.OData.xml'
    # The source generator emits AddXOData; the package brings it through its Core dependency and ships no analyzer.
    if grep -q '^analyzers/' <<<"$listing"; then
      echo "the OData package must have no analyzers/ entry" >&2
      failed=1
    fi
    generator=''
    ;;
  graphql)
    require_file 'lib/net11.0/LittleMonkeyGene.GraphQL.dll'
    require_file 'lib/net11.0/LittleMonkeyGene.GraphQL.xml'
    # Roots the Hot Chocolate assemblies a trimmed or Native AOT host needs to build its schema.
    require_file 'buildTransitive/LittleMonkeyGene.GraphQL.props'
    # The source generator emits AddXGraphQL; the package brings it through its Core dependency and ships no analyzer.
    if grep -q '^analyzers/' <<<"$listing"; then
      echo "the GraphQL package must have no analyzers/ entry" >&2
      failed=1
    fi
    generator=''
    ;;
  *)
    echo "unknown package kind: $kind (expected core, odata or graphql)" >&2
    exit 2
    ;;
esac
require_file 'README.md'
require_file 'THIRD-PARTY-NOTICES.md'

if [[ -n "$generator" ]] && grep -Eq "^lib/.*${generator}\$" <<<"$listing"; then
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

# The adapters use Core internals, so they pin the exact Core version and keep its generator (AddXApi).
if [[ "$kind" == "odata" || "$kind" == "graphql" ]]; then
  version="$(grep -Eo '<version>[^<]+</version>' <<<"$nuspec" | head -n1 | sed -E 's#</?version>##g')"
  core_dependency="$(grep -E '<dependency id="LittleMonkeyGene\.Core"' <<<"$nuspec" || true)"
  if ! grep -Fq "version=\"[${version}]\"" <<<"$core_dependency"; then
    echo "nuspec: must depend on LittleMonkeyGene.Core version=\"[${version}]\"" >&2
    failed=1
  fi
  if grep -Eq 'exclude="[^"]*Analyzers' <<<"$core_dependency"; then
    echo "nuspec: the LittleMonkeyGene.Core dependency must not exclude Analyzers" >&2
    failed=1
  fi
fi

if [[ "$failed" -ne 0 ]]; then
  exit 1
fi

echo "package layout ok: $package"
