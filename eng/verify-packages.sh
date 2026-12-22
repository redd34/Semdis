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
shopt -s nullglob
nupkgs=("$dir"/*.nupkg)
shopt -u nullglob
if [ "${#nupkgs[@]}" -eq 0 ]; then echo "FAIL: no .nupkg files in $dir" >&2; exit 1; fi
fail=0
versions=()

err() { echo "FAIL: $*" >&2; fail=1; }

# grep reads from a here-string, not a pipe: grep -q stops at the first match, and with pipefail the broken pipe looks like "not found".
# Every package in the folder is checked, so a new packable project is covered without editing this list.
for nupkg in "${nupkgs[@]}"; do
  snupkg="${nupkg%.nupkg}.snupkg"
  listing="$(unzip -Z1 "$nupkg")"
  nuspecs="$(printf '%s\n' "$listing" | grep -E '^[^/]+\.nuspec$' || true)"
  if [ -z "$nuspecs" ] || [ "$(printf '%s\n' "$nuspecs" | wc -l | tr -d ' ')" -ne 1 ]; then err "$nupkg: expected exactly one .nuspec"; continue; fi
  id="${nuspecs%.nuspec}"
  if [ ! -f "$snupkg" ]; then err "$id: symbol package $snupkg missing"; continue; fi

  nuspec="$(unzip -p "$nupkg" "$id.nuspec")"
  symbols="$(unzip -Z1 "$snupkg")"

  version="$(printf '%s' "$nuspec" | sed -n 's|.*<version>\(.*\)</version>.*|\1|p' | head -1)"
  versions+=("$version")
  [ -n "$version" ] || err "$id: no version in nuspec"
  if [ -n "$expect" ] && [ "$version" != "$expect" ]; then err "$id: version $version, expected $expect"; fi

  grep -q '<license type="expression">MIT</license>' <<<"$nuspec" || err "$id: MIT license expression missing"
  grep -q '<readme>README.md</readme>' <<<"$nuspec" || err "$id: readme missing in nuspec"
  grep -q '<repository type="git" url="https://github.com/redd34/Semdis"' <<<"$nuspec" || err "$id: repository url missing"
  grep -Eq '<repository [^>]*commit="[0-9a-f]{40}"' <<<"$nuspec" || err "$id: repository commit missing (SourceLink needs it)"
  grep -qx 'README.md' <<<"$listing" || err "$id: README.md not in package"
  grep -qx "lib/net10.0/$id.dll" <<<"$listing" || err "$id: lib/net10.0/$id.dll missing"
  grep -qx "lib/net10.0/$id.xml" <<<"$listing" || err "$id: XML documentation file missing"
  grep -qx "lib/net10.0/$id.pdb" <<<"$symbols" || err "$id: pdb missing in symbol package"
  if [ "$id" = "Semdis.Dashboard" ]; then
    # The page is embedded in the assembly, so look for the resource names there. grep -a reads the binary as text.
    dll="$(mktemp)"
    unzip -p "$nupkg" "lib/net10.0/$id.dll" >"$dll"
    for part in html css js; do
      grep -aq "Semdis.Dashboard.Page.dashboard.$part" "$dll" || err "$id: dashboard.$part is not embedded"
    done
    rm -f "$dll"
    grep -q '<frameworkReference name="Microsoft.AspNetCore.App"' <<<"$nuspec" || err "$id: ASP.NET Core framework reference missing"
  fi
  echo "ok  $id $version"
done

shopt -s nullglob
for snupkg in "$dir"/*.snupkg; do
  [ -f "${snupkg%.snupkg}.nupkg" ] || err "$snupkg: no matching .nupkg"
done
shopt -u nullglob

if [ "${#versions[@]}" -gt 0 ] && [ "$(printf '%s\n' "${versions[@]}" | sort -u | wc -l | tr -d ' ')" -ne 1 ]; then
  err "package versions differ: ${versions[*]}"
fi

if [ "$fail" -ne 0 ]; then echo "Package verification failed." >&2; exit 1; fi
echo "Package verification passed."
