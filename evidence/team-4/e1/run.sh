#!/bin/sh
# The conformance kit passes four stores that each have a one-line bug.
cd "$(dirname "$0")/../.." || exit 1
dotnet build hackathon/e1/KitTests/KitTests.csproj -c Release -v q -nologo -m:2 >/dev/null || { echo "build failed"; exit 1; }
dotnet build hackathon/e1/Demo/Demo.csproj -c Release -v q -nologo -m:2 >/dev/null || { echo "build failed"; exit 1; }
T=hackathon/e1/KitTests/bin/Release/net10.0/KitTests
ok=1
echo "== 1. The shipped kit (Gap_ tests excluded), one store per line =="
for c in Correct ForgetsToNormalize UpsertKeepsOldTags UpsertKeepsOldExpiry ExpiryFilteredAfterTop1; do
  out=$($T -class "KitGaps.$c" -method- '*Gap_*' -noColor 2>&1); rc=$?
  echo "$c: exit=$rc $(echo "$out" | grep -E 'Total: ' | sed -E 's/.*(Total:.*Skipped: [0-9]+).*/\1/')"
  [ $rc -eq 0 ] || ok=0
done
echo "== 2. What an application sees (public facade) =="
demo=$(dotnet hackathon/e1/Demo/bin/Release/net10.0/Demo.dll); echo "$demo"
echo "$demo" | grep -q 'ForgetsToNormalize] .*HIT' || ok=0
echo "$demo" | grep -q 'UpsertKeepsOldTags] .*still served' || ok=0
echo "$demo" | grep -q 'UpsertKeepsOldExpiry] .*still served' || ok=0
echo "== 3. The four proposed tests: each bug fails one, the correct store passes all =="
for c in ShippedInMemory Correct ForgetsToNormalize UpsertKeepsOldTags UpsertKeepsOldExpiry ExpiryFilteredAfterTop1; do
  out=$($T -method "KitGaps.$c.Gap_*" -noColor 2>&1); rc=$?
  echo "$c: exit=$rc failed=[$(echo "$out" | grep -E 'Gap_[A-Za-z0-9]+ \[FAIL\]' | sed -E 's/.*\.(Gap_[A-Za-z0-9]+) \[FAIL\].*/\1/' | tr '\n' ' ')]"
  if [ $c = Correct ] || [ $c = ShippedInMemory ]; then [ $rc -eq 0 ] || ok=0; else [ $rc -ne 0 ] || ok=0; fi
done
[ $ok = 1 ] && echo "RESULT: REPRODUCED" || echo "RESULT: NOT REPRODUCED"
