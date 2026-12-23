#!/usr/bin/env bash
# Local quality gate. Mirrors CI and adds coverage, Roslynator, a pack-and-verify check and (optionally) deep inspections and mutation testing.
# Usage: eng/lint.sh [--deep] [--mutation] [--deep-only] [--mutation-only] [--project <ProjectName>]
# --deep-only and --mutation-only skip the normal gate and run just that one extra check (CI runs them as separate jobs).
# --project (or STRYKER_PROJECT) limits mutation testing to one source project, for example Semdis.InMemory; CI runs one per matrix leg, with its own break threshold in STRYKER_BREAK.
set -euo pipefail

deep=false
mutation=false
gate=true
project="${STRYKER_PROJECT:-}"
while [ $# -gt 0 ]; do
  arg="$1"; shift
  case "$arg" in
    --deep) deep=true ;;
    --mutation) mutation=true ;;
    --deep-only) deep=true; gate=false ;;
    --mutation-only) mutation=true; gate=false ;;
    --project) project="${1:?--project needs a project name}"; shift ;;
    -h|--help) sed -n '2,5p' "$0"; exit 0 ;;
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
  stryker_args=(--config-file stryker-config.json --output artifacts/stryker)
  [ -n "$project" ] && stryker_args+=(--project "$project.csproj")
  [ -n "${STRYKER_BREAK:-}" ] && stryker_args+=(--break-at "$STRYKER_BREAK")
  # The store tests that start database containers also reference Semdis.Abstractions. Its mutants run on a copy of the solution without
  # them: a set of containers for each test process costs far more time than those tests add. Stryker reads the project paths from the
  # working directory, so the copy is in the root and removed afterwards.
  if [ "$project" = "Semdis.Abstractions" ]; then
    mutation_sln="Semdis.mutation.$$.slnx" # its own name, so two runs at once do not share it
    trap 'rm -f "$mutation_sln"' EXIT
    grep -Ev 'tests/Semdis\.Storage\.(CosmosDb|DynamoDb|MongoDb|Qdrant|Redis)\.Tests/' "$sln" > "$mutation_sln"
    stryker_args+=(--solution "$mutation_sln")
  fi
  dotnet dotnet-stryker "${stryker_args[@]}"
fi

step "All checks passed"
