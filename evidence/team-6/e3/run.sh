#!/usr/bin/env bash
# First run downloads all-MiniLM-L6-v2 and the QQP dev split (about 130 MB) into the eval temp folder, checked by SHA-256.
# No API key: a public dataset and a local model stand in for your traffic and your embedder.
cd "$(dirname "$0")/../.."
dotnet build hackathon/e3/app/app.csproj -c Release -m:4 -v q --nologo >hackathon/e3/build.log 2>&1 || { grep -m10 error hackathon/e3/build.log; echo "RESULT: SPIKE FAILS"; exit 1; }
dotnet hackathon/e3/app/bin/Release/net10.0/e3.dll
