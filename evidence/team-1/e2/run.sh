#!/usr/bin/env bash
set -e
cd "$(dirname "$0")/../.."
dotnet build hackathon/e2/Repro.csproj -c Release -v q -nologo -clp:ErrorsOnly >&2
dotnet hackathon/e2/bin/Release/net10.0/Repro.dll
