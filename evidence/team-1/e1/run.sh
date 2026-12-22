#!/usr/bin/env bash
set -e
cd "$(dirname "$0")/../.."
dotnet build hackathon/e1/Repro.csproj -c Release -v q -nologo -clp:ErrorsOnly >&2
dotnet hackathon/e1/bin/Release/net10.0/Repro.dll
