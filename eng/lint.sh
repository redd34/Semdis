#!/usr/bin/env bash
# Local quality gate. Mirrors CI and adds coverage, Roslynator, a pack-and-verify check and (optionally) deep inspections and mutation testing.
# Usage: eng/lint.sh [--deep] [--mutation] [--deep-only] [--mutation-only]
# --deep-only and --mutation-only skip the normal gate and run just that one extra check (CI runs them as separate jobs).
set -euo pipefail

deep=false
mutation=false
gate=true
for arg in "$@"; do
  case "$arg" in
    --deep) deep=true ;;
    --mutation) mutation=true ;;
    --deep-only) deep=true; gate=false ;;
    --mutation-only) mutation=true; gate=false ;;
    -h|--help) sed -n '2,4p' "$0"; exit 0 ;;
    *) echo "Unknown option: $arg" >&2; exit 2 ;;
  esac
done

cd "$(dirname "$0")/.."
sln="Semdis.slnx"
artifacts="artifacts"

step() { printf '\n==> %s\n' "$*"; }

step "Restore tools"
dotnet tool restore

step "Restore packages"
dotnet restore "$sln"

if ! $gate; then
  if $deep; then
    # inspectcode runs with --no-build, so the solution must be built first.
    step "Build"
    dotnet build "$sln" -c Release --no-restore
  fi
else

step "Format (verify only)"
dotnet format "$sln" --verify-no-changes --no-restore

step "Build (analyzers, warnings as errors)"
dotnet build "$sln" -c Release --no-restore

step "Test with coverage"
rm -rf "$artifacts/test-results" "$artifacts/coverage"
dotnet test --solution "$sln" -c Release --no-build \
  --results-directory "$artifacts/test-results" \
  --coverage --coverage-output-format cobertura

step "Coverage report"
dotnet reportgenerator \
  "-reports:$artifacts/test-results/**/*.cobertura.xml" \
  "-targetdir:$artifacts/coverage" \
  "-reporttypes:TextSummary;Html" \
  "-assemblyfilters:+Semdis*;-*.Tests"
cat "$artifacts/coverage/Summary.txt"

step "Roslynator analyze"
# RS0025 is excluded: the Roslynator CLI loads the PublicAPI files twice and reports every symbol as a duplicate (the real build does not).
dotnet roslynator analyze "$sln" --severity-level warning --ignore-compiler-diagnostics --ignored-diagnostics RS0025

step "Pack and verify packages"
rm -rf "$artifacts/packages"
dotnet pack "$sln" -c Release --no-build --output "$artifacts/packages"
bash eng/verify-packages.sh

fi

if $deep; then
  step "ReSharper inspectcode"
  mkdir -p "$artifacts/inspectcode"
  dotnet jb inspectcode "$sln" \
    --output="$artifacts/inspectcode/inspectcode.sarif" --format=Sarif \
    --severity=WARNING --no-build --verbosity=WARN
  # inspectcode exits 0 even with findings, so fail on any result in the SARIF.
  if grep -q '"ruleId"' "$artifacts/inspectcode/inspectcode.sarif"; then
    echo "inspectcode reported warnings; see $artifacts/inspectcode/inspectcode.sarif" >&2
    exit 1
  fi
fi

if $mutation; then
  step "Stryker mutation testing"
  dotnet dotnet-stryker --config-file stryker-config.json --output artifacts/stryker
fi

step "All checks passed"
