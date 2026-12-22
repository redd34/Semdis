#!/usr/bin/env bash
# Repro on the unchanged code, then the same program on a throwaway copy of src/ with change.patch applied.
# "run.sh measure" also prints latencies before and after (run that alone on an idle machine).
set -euo pipefail
cd "$(dirname "$0")/../.."
root="$PWD"; entry="$root/hackathon/e1"
work="$(cd "$(mktemp -d)" && pwd -P)"; trap 'rm -rf "$work"' EXIT
mkdir -p "$work/tree" && cp -R src Directory.Build.props Directory.Packages.props global.json .editorconfig BannedSymbols*.txt "$work/tree/"
find "$work/tree" -type d \( -name bin -o -name obj \) -prune -exec rm -rf {} +
(cd "$work/tree" && git apply "$entry/change.patch")
build() { dotnet build "$1" -c Release --artifacts-path "$2" ${3:+-p:SrcRoot="$3"} --nologo -v q -nodeReuse:false -p:RunAnalyzers=false -p:MinVerSkip=true </dev/null >"$work/build.log" 2>&1 || { cat "$work/build.log"; exit 1; }; }

build "$entry/repro" "$work/before"
build "$entry/repro" "$work/after" "$work/tree/src"
echo "== before (unchanged source)"
before="$(dotnet "$work/before/bin/Repro/release/Repro.dll")"; echo "$before"
echo; echo "== after (change.patch: exact lookups no longer take the partition lock)"
dotnet "$work/after/bin/Repro/release/Repro.dll" | sed 's/^RESULT:/patched program says:/'
if [[ "${1:-}" == measure ]]; then
  build "$entry/measure" "$work/mbefore"; build "$entry/measure" "$work/mafter" "$work/tree/src"
  echo; echo "== measure before"; dotnet "$work/mbefore/bin/Measure/release/Measure.dll"
  echo "== measure after";        dotnet "$work/mafter/bin/Measure/release/Measure.dll"
fi
echo
tail -n 1 <<<"$before"
