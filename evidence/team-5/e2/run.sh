#!/usr/bin/env bash
# Needs: .NET SDK, and uv (to fetch the official OpenAI Python SDK).
set -euo pipefail
cd "$(dirname "$0")/../.."
dotnet build hackathon/e2/gateway.csproj -c Release -v q -clp:ErrorsOnly >/dev/null || { dotnet build hackathon/e2/gateway.csproj -c Release; exit 1; }
log=$(mktemp); pid=""
trap '[ -n "$pid" ] && kill "$pid" 2>/dev/null; rm -f "$log"' EXIT
ok=1
for mode in Observe Serve; do
  dotnet hackathon/e2/bin/Release/net10.0/gateway.dll --urls http://127.0.0.1:0 --mode "$mode" >"$log" 2>&1 & pid=$!
  url=""
  for _ in $(seq 100); do url=$(sed -n 's/.*Now listening on: \(http[^ ]*\).*/\1/p' "$log" | head -1); [ -n "$url" ] && break; sleep 0.2; done
  [ -n "$url" ] || { cat "$log"; break; }
  uv run --no-project --quiet --with openai==2.15.0 python hackathon/e2/client.py "$url" "$mode" || ok=0
  if [ "$mode" = Serve ]; then
    echo "  same thing with curl:"
    curl -s -i "$url/v1/chat/completions" -H "Authorization: Bearer sk-team-a" -H 'Content-Type: application/json' \
      -d '{"model":"gpt-test","temperature":0,"messages":[{"role":"user","content":"How do I reset my password?"}]}' | tr -d '\r' | grep -E '^(x-semdis|\{)'
  fi
  kill "$pid"; wait "$pid" 2>/dev/null || true; pid=""
done
if [ "$ok" = 1 ] && [ -n "$url" ]; then echo "RESULT: SPIKE WORKS"; else echo "RESULT: SPIKE FAILS"; fi
