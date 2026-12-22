#!/bin/sh
# Spike: an index conformance kit catches index mistakes the store kit lets through.
cd "$(dirname "$0")/../.." || exit 1
dotnet build hackathon/e3/Spike/Spike.csproj -c Release -v q -nologo -m:2 >/dev/null || { echo "build failed"; exit 1; }
T=hackathon/e3/Spike/bin/Release/net10.0/Spike
ok=1
summary() { grep -E 'Total: ' | sed -E 's/.*(Total:.*Skipped: [0-9]+).*/\1/'; }
echo "== Wrong answer from an index with a one-line mistake =="
d=$($T -class Spike.Demo -showLiveOutput -noColor 2>&1 | grep -o 'DEMO:.*'); echo "$d"
echo "$d" | grep -q 'Account closed' || ok=0
echo "== Shipped STORE kit, run over InMemoryStore with each index =="
for b in None RemoveAtForgetsToMoveLast ReplaceIgnored IgnoresQueryNorm IgnoresExpiry; do
  out=$($T -class Spike.StoreKit_$b -noColor 2>&1); echo "  $b: exit=$? $(echo "$out" | summary)"
done
echo "== Proposed INDEX kit (one differential test) =="
for b in ShippedFlat ShippedTwoStep None RemoveAtForgetsToMoveLast ReplaceIgnored IgnoresQueryNorm IgnoresExpiry; do
  out=$($T -class Spike.IndexKit_$b -noColor 2>&1); rc=$?
  echo "  $b: exit=$rc $(echo "$out" | grep -oE 'step [0-9]+: .*' | head -1)"
  case $b in ShippedFlat|ShippedTwoStep|None) [ $rc -eq 0 ] || ok=0 ;; *) [ $rc -ne 0 ] || ok=0 ;; esac
done
[ $ok = 1 ] && echo "RESULT: SPIKE WORKS" || echo "RESULT: SPIKE FAILS"
