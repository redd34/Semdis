#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
ROOT="$PWD"
HERE="$ROOT/hackathon/e2"
WORK="$HERE/.work"
rm -rf "$WORK" "$HERE/app/bin" "$HERE/app/obj"
mkdir -p "$WORK/src-copy"
export NUGET_PACKAGES="$HERE/.nuget"
tar --exclude=./hackathon --exclude=./.git --exclude='bin' --exclude='obj' -cf - . | tar -xf - -C "$WORK/src-copy"

run() { # $1 label, $2 output dir, then msbuild properties
  local label="$1" out="$2"; shift 2
  echo "=== $label"
  rm -rf "$HERE/app/obj" "$HERE/app/bin"
  dotnet build "$HERE/app/App.csproj" -c Release -o "$out" -v q -m:4 "$@" >"$WORK/build.log" 2>&1 || { grep -E ' error' "$WORK/build.log" | head; exit 1; }
  dotnet "$out/App.dll"
}

run "A. published 0.1.0-preview.2" "$WORK/a" | tee "$WORK/a.txt"
run "B. current source" "$WORK/b" -p:SemdisRoot="$WORK/src-copy" -p:RunAnalyzers=false | tee "$WORK/b.txt"

ok=1
for f in "$WORK/a.txt" "$WORK/b.txt"; do
  [ "$(grep -c 'one-liner.*the embedding dimensions are unknown' "$f")" = 2 ] || ok=0
  grep -q 'AsIEmbeddingGenerator(1536), 0.9f): OK' "$f" || ok=0
done
rm -rf "$WORK" "$HERE/app/bin" "$HERE/app/obj"
[ $ok = 1 ] && echo "RESULT: REPRODUCED" || echo "RESULT: NOT REPRODUCED"
