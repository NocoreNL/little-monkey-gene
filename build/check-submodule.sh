#!/usr/bin/env bash
# Fails when the OpenAPI converter's git submodule (src/LittleMonkeyGene.OData/OpenApi/Upstream) is not checked out, with the
# same message as the build of LittleMonkeyGene.OData, or when it is checked out at another commit than the one pinned.
# Usage: build/check-submodule.sh
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
path='src/LittleMonkeyGene.OData/OpenApi/Upstream'

if [[ ! -d "${root}/${path}/src" ]]; then
  echo "The OpenAPI converter is a git submodule; run: git submodule update --init" >&2
  exit 1
fi

pinned="$(git -C "$root" ls-tree HEAD "$path" | awk '{print $3}')"
actual="$(git -C "${root}/${path}" rev-parse HEAD)"
if [[ -n "$pinned" && "$pinned" != "$actual" ]]; then
  echo "The OpenAPI converter submodule is at ${actual}, not at the pinned ${pinned}; run: git submodule update --init" >&2
  exit 1
fi

echo "OpenAPI converter submodule ok: ${actual}"
