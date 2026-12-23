#!/usr/bin/env pwsh
# Local quality gate. Mirrors CI and adds coverage, Roslynator, a pack-and-verify check and (optionally) deep inspections and mutation testing.
# Usage: eng/lint.ps1 [-Deep] [-Mutation] [-DeepOnly] [-MutationOnly] [-Project <ProjectName>]
# -DeepOnly and -MutationOnly skip the normal gate and run just that one extra check.
# -Project (or $env:STRYKER_PROJECT) limits mutation testing to one source project, for example Semdis.InMemory.
[CmdletBinding()]
param(
    [switch]$Deep,
    [switch]$Mutation,
    [switch]$DeepOnly,
    [switch]$MutationOnly,
    [string]$Project = $env:STRYKER_PROJECT
)

$ErrorActionPreference = 'Stop'
$Gate = -not ($DeepOnly -or $MutationOnly)
if ($DeepOnly) { $Deep = $true }
if ($MutationOnly) { $Mutation = $true }
Set-Location (Join-Path $PSScriptRoot '..')
$sln = 'Semdis.slnx'
$artifacts = 'artifacts'

function Step([string]$Name) { Write-Host "`n==> $Name" }

function Invoke-Checked {
    param([Parameter(Mandatory, ValueFromRemainingArguments)][string[]]$Command)
    & $Command[0] $Command[1..($Command.Length - 1)]
    if ($LASTEXITCODE -ne 0) { throw "Command failed with exit code ${LASTEXITCODE}: $($Command -join ' ')" }
}

Step 'Restore tools'
Invoke-Checked dotnet tool restore

Step 'Restore packages'
Invoke-Checked dotnet restore $sln

if (-not $Gate) {
    if ($Deep) {
        # inspectcode runs with --no-build, so the solution must be built first.
        Step 'Build'
        Invoke-Checked dotnet build $sln -c Release --no-restore
    }
} else {

Step 'Format (verify only)'
Invoke-Checked dotnet format $sln --verify-no-changes --no-restore

Step 'Build (analyzers, warnings as errors)'
Invoke-Checked dotnet build $sln -c Release --no-restore

Step 'Test with coverage'
Remove-Item -Recurse -Force "$artifacts/test-results", "$artifacts/coverage" -ErrorAction SilentlyContinue
Invoke-Checked dotnet test --solution $sln -c Release --no-build `
    --results-directory "$artifacts/test-results" `
    --coverage --coverage-output-format cobertura

Step 'Coverage report'
Invoke-Checked dotnet reportgenerator `
    "-reports:$artifacts/test-results/**/*.cobertura.xml" `
    "-targetdir:$artifacts/coverage" `
    '-reporttypes:TextSummary;Html' `
    '-assemblyfilters:+Semdis*;-*.Tests'
Get-Content "$artifacts/coverage/Summary.txt"

Step 'Roslynator analyze'
# RS0025 is excluded: the Roslynator CLI loads the PublicAPI files twice and reports every symbol as a duplicate (the real build does not).
Invoke-Checked dotnet roslynator analyze $sln --severity-level warning --ignore-compiler-diagnostics --ignored-diagnostics RS0025

Step 'Pack and verify packages'
Remove-Item -Recurse -Force "$artifacts/packages" -ErrorAction SilentlyContinue
Invoke-Checked dotnet pack $sln -c Release --no-build --output "$artifacts/packages"
# The package check is a bash script; on Windows it runs through bash from Git for Windows.
Invoke-Checked bash eng/verify-packages.sh

}

if ($Deep) {
    Step 'ReSharper inspectcode'
    New-Item -ItemType Directory -Force "$artifacts/inspectcode" | Out-Null
    Invoke-Checked dotnet jb inspectcode $sln `
        "--output=$artifacts/inspectcode/inspectcode.sarif" --format=Sarif `
        --severity=WARNING --no-build --verbosity=WARN
    # inspectcode exits 0 even with findings, so fail on any result in the SARIF.
    if (Select-String -Path "$artifacts/inspectcode/inspectcode.sarif" -Pattern '"ruleId"' -Quiet) {
        throw "inspectcode reported warnings; see $artifacts/inspectcode/inspectcode.sarif"
    }
}

if ($Mutation) {
    Step 'Stryker mutation testing'
    $strykerArgs = @('--config-file', 'stryker-config.json', '--output', 'artifacts/stryker')
    if ($Project) { $strykerArgs += @('--project', "$Project.csproj") }
    if ($env:STRYKER_BREAK) { $strykerArgs += @('--break-at', $env:STRYKER_BREAK) }
    # The store tests that start database containers also reference Semdis.Abstractions. Its mutants run on a copy of the solution without
    # them: a set of containers for each test process costs far more time than those tests add. Stryker reads the project paths from the
    # working directory, so the copy is in the root and removed afterwards.
    $mutationSln = $null
    if ($Project -eq 'Semdis.Abstractions') {
        $mutationSln = "Semdis.mutation.$PID.slnx" # its own name, so two runs at once do not share it
        Get-Content $sln |
            Where-Object { $_ -notmatch 'tests/Semdis\.Storage\.(CosmosDb|DynamoDb|MongoDb|Qdrant|Redis)\.Tests/' } |
            Set-Content $mutationSln
        $strykerArgs += @('--solution', $mutationSln)
    }
    try { Invoke-Checked dotnet dotnet-stryker @strykerArgs }
    finally { if ($mutationSln) { Remove-Item -Force $mutationSln -ErrorAction SilentlyContinue } }
}

Step 'All checks passed'
