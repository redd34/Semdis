#!/usr/bin/env bash
# First run downloads all-MiniLM-L6-v2 and the QQP dev split (about 130 MB) into the eval temp folder, checked by SHA-256.
# --measure prints the cost of the second search; run it alone on an idle machine.
cd "$(dirname "$0")/../.."
dotnet build hackathon/e2/app/app.csproj -c Release -m:4 -v q --nologo >hackathon/e2/build.log 2>&1 || { grep -m10 error hackathon/e2/build.log; echo "RESULT: SPIKE FAILS"; exit 1; }
dotnet hackathon/e2/app/bin/Release/net10.0/e2.dll "$@"
