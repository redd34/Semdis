#!/bin/sh
# A custom eviction policy keeps removed entries alive; the shipped one does not.
cd "$(dirname "$0")/../.." || exit 1
ROOT=$(pwd)
P=hackathon/e2/Repro
rm -rf "$P/bin" "$P/obj"
dotnet build $P/Repro.csproj -c Release -v q -nologo -m:2 >/dev/null || { echo "build failed"; exit 1; }
echo "== Today's public API =="
out=$(dotnet $P/bin/Release/net10.0/Repro.dll); echo "$out"

# The proposed fix, applied to a throw-away copy of the sources.
tmp="$ROOT/hackathon/e2/.patched"
rm -rf "$tmp"; mkdir -p "$tmp"
cp -R src hackathon Directory.Build.props Directory.Packages.props global.json BannedSymbols.txt BannedSymbols.Engine.txt "$tmp/"
rm -rf "$tmp"/hackathon/e2/.patched "$tmp"/hackathon/*/bin "$tmp"/hackathon/*/*/bin "$tmp"/hackathon/*/obj "$tmp"/hackathon/*/*/obj
find "$tmp/src" -type d \( -name bin -o -name obj \) -prune -exec rm -rf {} +
(cd "$tmp" && patch -s -p1 < hackathon/e2/change.patch) || { echo "patch failed"; exit 1; }
# the patch adds public API, so the public API analyzer is switched off for this throw-away build
sed -i.bak 's#<NoWarn>.*</NoWarn>#<NoWarn>$(NoWarn);SEMDIS001;NU1903</NoWarn>#' "$tmp/hackathon/Directory.Build.props"
sed -i.bak 's#<Compile Include="../FifoEvictionPolicy.cs;../SelfCompactingFifo.cs" />#<Compile Include="../FifoEvictionPolicy.cs;../SelfCompactingFifo.cs;../HandleFifo.cs" />#' "$tmp/$P/Repro.csproj"
dotnet build "$tmp/$P/Repro.csproj" -c Release -v q -nologo -m:2 -p:DefineConstants=HANDLE -p:RunAnalyzers=false >/dev/null || { echo "patched build failed"; exit 1; }
echo "== With change.patch (Semdis.Abstractions only) =="
fixed=$(dotnet "$tmp/$P/bin/Release/net10.0/Repro.dll"); echo "$fixed" | grep -E 'HandleFifo|^[AB]\.'
rm -rf "$tmp"

if echo "$out" | grep -q 'FifoEvictionPolicy .*policy tracks= 20000' && echo "$out" | grep -q 'FifoEvictionPolicy .*still in memory=True' \
   && echo "$out" | grep -q 'ClockEvictionPolicy .*still in memory=False' && echo "$fixed" | grep -q 'HandleFifo .*still in memory=False'
then echo "RESULT: REPRODUCED"; else echo "RESULT: NOT REPRODUCED"; fi
