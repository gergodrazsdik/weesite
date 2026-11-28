#!/bin/bash
# Copy the browser packages package.json pins into the web root, as they come: no bundler, the
# import map finds them (T-0226). Each package's production modules go to
# src/Weesite.Web/wwwroot/lib/<package>/ with its licence and an exports.json: the name, version and
# exports of its package.json, which the import map reads. Not the package.json itself: GitHub's
# dependency graph would read its devDependencies as the site's (F-0282). Its Node and development
# builds, types and source maps stay out. Installed from package-lock.json into a temporary folder
# with `npm ci --ignore-scripts`, so nothing a package ships runs here.
#
# Usage:
#   scripts/vendor.sh          write wwwroot/lib/ from the lockfile (`just vendor`)
#   scripts/vendor.sh --check  fail when wwwroot/lib/ isn't what the lockfile gives (`just lint-core`)
#
# Like scripts/with-tool.sh, a missing npm is skipped locally and fails in CI (WEESITE_REQUIRE_TOOLS=1).
set -euo pipefail

cd "$(dirname "$0")/.."

# The packages the pages load; the lockfile's others are for Node or types only.
packages=(lit lit-html lit-element @lit/reactive-element)
lib=src/Weesite.Web/wwwroot/lib

check=0
if [ "${1:-}" = --check ]; then
  check=1
fi

if ! command -v npm >/dev/null 2>&1; then
  if [ "${WEESITE_REQUIRE_TOOLS:-0}" = 1 ] || [ "$check" = 0 ]; then
    echo "error: npm is not installed (required). Run 'just doctor' for install hints." >&2
    exit 127
  fi
  echo "SKIPPED: npm is not installed, so the vendored packages weren't checked. Run 'just doctor' for install hints." >&2
  exit 0
fi

work=$(mktemp -d)
trap 'rm -rf "$work"' EXIT
cp package.json package-lock.json "$work/"
npm ci --prefix "$work" --ignore-scripts --no-audit --no-fund --loglevel=error >/dev/null

out="$work/lib"
for package in "${packages[@]}"; do
  from="$work/node_modules/$package"
  if [ ! -d "$from" ]; then
    echo "vendor: $package isn't in package-lock.json" >&2
    exit 1
  fi
  (
    cd "$from"
    find . -type f \( -name '*.js' -o -name 'LICENSE*' \) \
      -not -path '*/development/*' -not -path './node/*' -not -path './node_modules/*' -not -name '*.d.ts' -print0
  ) | while IFS= read -r -d '' file; do
    mkdir -p "$out/$package/$(dirname "$file")"
    cp "$from/$file" "$out/$package/$file"
  done
  node -e 'const m = require(process.argv[1]); process.stdout.write(JSON.stringify({ name: m.name, version: m.version, exports: m.exports }, null, 2) + "\n");' \
    "$from/package.json" >"$out/$package/exports.json"
done

if [ "$check" = 1 ]; then
  if ! diff -r "$out" "$lib" >/dev/null 2>&1; then
    echo "vendor: $lib isn't what package-lock.json gives. Run 'just vendor' and commit the result." >&2
    diff -rq "$out" "$lib" >&2 || true
    exit 1
  fi
  echo "vendor: $lib matches package-lock.json"
  exit 0
fi

rm -rf "$lib"
mkdir -p "$(dirname "$lib")"
cp -r "$out" "$lib"
echo "vendor: $(find "$lib" -type f | wc -l) files in $lib"
