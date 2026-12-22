#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")/../.."
dotnet build hackathon/e1/repro.csproj -c Release -v q -clp:ErrorsOnly >/dev/null || { dotnet build hackathon/e1/repro.csproj -c Release; exit 1; }
dotnet hackathon/e1/bin/Release/net10.0/repro.dll
