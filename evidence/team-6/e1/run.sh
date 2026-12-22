#!/usr/bin/env bash
# No downloads, no network: a fake chat client and a fake embedder.
cd "$(dirname "$0")/../.."
dotnet build hackathon/e1/app/app.csproj -c Release -m:4 -v q --nologo >hackathon/e1/build.log 2>&1 || { grep -m10 error hackathon/e1/build.log; echo "RESULT: SPIKE FAILS"; exit 1; }
dotnet hackathon/e1/app/bin/Release/net10.0/e1.dll
