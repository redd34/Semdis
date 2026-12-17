#!/usr/bin/env bash
# Checks the packed NuGet packages in artifacts/packages (offline, no network).
# Usage: eng/verify-packages.sh [--expect-version X] [--dir DIR]
#   --expect-version X  fail unless every package has exactly this version (a leading v is ignored)
#   --dir DIR           where the packages are (default artifacts/packages)
set -euo pipefail

expect=""
dir="artifacts/packages"
while [ $# -gt 0 ]; do
  case "$1" in
    --expect-version) expect="${2#v}"; shift 2 ;;
    --dir) dir="$2"; shift 2 ;;
    -h|--help) sed -n '2,5p' "$0"; exit 0 ;;
    *) echo "Unknown option: $1" >&2; exit 2 ;;
  esac
done

command -v unzip >/dev/null 2>&1 || { echo 'unzip is required but was not found on PATH' >&2; exit 2; }

cd "$(dirname "$0")/.."
packages=(Semdis.Abstractions Semdis.InMemory Semdis Semdis.Extensions.AI)
fail=0
versions=()

err() { echo "FAIL: $*" >&2; fail=1; }

for id in "${packages[@]}"; do
  nupkgs=("$dir/$id".[0-9]*.nupkg)
  snupkgs=("$dir/$id".[0-9]*.snupkg)
  if [ ! -f "${nupkgs[0]}" ] || [ "${#nupkgs[@]}" -ne 1 ]; then err "$id: expected exactly one .nupkg in $dir"; continue; fi
  if [ ! -f "${snupkgs[0]}" ] || [ "${#snupkgs[@]}" -ne 1 ]; then err "$id: expected exactly one .snupkg in $dir"; continue; fi
  nupkg="${nupkgs[0]}"
  snupkg="${snupkgs[0]}"

  listing="$(unzip -Z1 "$nupkg")"
  nuspec="$(unzip -p "$nupkg" "$id.nuspec")"
  symbols="$(unzip -Z1 "$snupkg")"

  version="$(printf '%s' "$nuspec" | sed -n 's|.*<version>\(.*\)</version>.*|\1|p' | head -1)"
  versions+=("$version")
  [ -n "$version" ] || err "$id: no version in nuspec"
  if [ -n "$expect" ] && [ "$version" != "$expect" ]; then err "$id: version $version, expected $expect"; fi

  printf '%s' "$nuspec" | grep -q '<license type="expression">MIT</license>' || err "$id: MIT license expression missing"
  printf '%s' "$nuspec" | grep -q '<readme>README.md</readme>' || err "$id: readme missing in nuspec"
  printf '%s' "$nuspec" | grep -q '<repository type="git" url="https://github.com/redd34/Semdis"' || err "$id: repository url missing"
  printf '%s' "$nuspec" | grep -Eq '<repository [^>]*commit="[0-9a-f]{40}"' || err "$id: repository commit missing (SourceLink needs it)"
  printf '%s\n' "$listing" | grep -qx 'README.md' || err "$id: README.md not in package"
  printf '%s\n' "$listing" | grep -qx "lib/net10.0/$id.dll" || err "$id: lib/net10.0/$id.dll missing"
  printf '%s\n' "$listing" | grep -qx "lib/net10.0/$id.xml" || err "$id: XML documentation file missing"
  printf '%s\n' "$symbols" | grep -qx "lib/net10.0/$id.pdb" || err "$id: pdb missing in symbol package"
  echo "ok  $id $version"
done

if [ "${#versions[@]}" -gt 0 ] && [ "$(printf '%s\n' "${versions[@]}" | sort -u | wc -l | tr -d ' ')" -ne 1 ]; then
  err "package versions differ: ${versions[*]}"
fi

if [ "$fail" -ne 0 ]; then echo "Package verification failed." >&2; exit 1; fi
echo "Package verification passed."
