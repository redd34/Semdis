#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
ROOT="$PWD"
HERE="$ROOT/hackathon/e1"
WORK="$HERE/.work"
rm -rf "$WORK" "$HERE/app/bin" "$HERE/app/obj"
mkdir -p "$WORK/src-copy"
export NUGET_PACKAGES="$HERE/.nuget"

# A throwaway copy of the source, so the repro never edits the worktree.
tar --exclude=./hackathon --exclude=./.git --exclude='bin' --exclude='obj' -cf - . | tar -xf - -C "$WORK/src-copy"

run() { # $1 label, $2 output dir, $3 program args, then msbuild properties
  local label="$1" out="$2" arg="$3"; shift 3
  echo "=== $label"
  rm -rf "$HERE/app/obj" "$HERE/app/bin"
  dotnet build "$HERE/app/App.csproj" -c Release -o "$out" -v q -m:4 "$@" >"$WORK/build.log" 2>&1 || { grep -E ' error' "$WORK/build.log" | head; exit 1; }
  dotnet "$out/App.dll" $arg
}

run "A. published 0.1.0-preview.2" "$WORK/a" "" | tee "$WORK/a.txt"
run "B. current source (controls: Serve verifier, IMatchGuard workaround)" "$WORK/b" "controls" -p:SemdisRoot="$WORK/src-copy" -p:RunAnalyzers=false | tee "$WORK/b.txt"
(cd "$WORK/src-copy" && git init -q . && git apply "$HERE/change.patch" && rm -rf .git)
run "C. current source + change.patch (bug absent)" "$WORK/c" "fixed" -p:Patched=true -p:SemdisRoot="$WORK/src-copy" -p:RunAnalyzers=false | tee "$WORK/c.txt"

ok=0
grep -q 'outcome=False, logs/tags([0-9]* lines)=False' "$WORK/a.txt" &&
grep -q 'outcome=False, logs/tags([0-9]* lines)=False' "$WORK/b.txt" &&
grep -q 'CachedQuestion = How do I reset my password?' "$WORK/b.txt" &&
grep -q 'MatchedQuestion = How do I reset my password?' "$WORK/c.txt" &&
grep -q 'MatchedQuestion = null' "$WORK/c.txt" && ok=1
rm -rf "$WORK" "$HERE/app/bin" "$HERE/app/obj"
[ $ok = 1 ] && echo "RESULT: REPRODUCED" || echo "RESULT: NOT REPRODUCED"
