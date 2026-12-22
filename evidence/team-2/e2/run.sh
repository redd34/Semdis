#!/usr/bin/env bash
# Starts a throwaway pgvector container, loads two identical tables that differ only in the embedding column's storage,
# and compares the pages each lookup touches. "run.sh measure" adds pgbench latencies (run that alone on an idle machine).
set -euo pipefail
cd "$(dirname "$0")/../.."
entry=hackathon/e2
grep -q 'ORDER BY -(embedding <#> $2::vector) DESC LIMIT 1' src/Semdis.Storage.PostgreSql/Constants/PostgreSqlConstants.cs \
  || { echo "the store's query changed; update bench.sh"; exit 1; }
name="semdis-hack-t2-e2-$$"
docker run -d --rm --name "$name" -e POSTGRES_PASSWORD=pg pgvector/pgvector:1.0.0-pg18 >/dev/null
trap 'docker rm -f "$name" >/dev/null 2>&1 || true' EXIT
until docker exec "$name" pg_isready -h 127.0.0.1 -U postgres >/dev/null 2>&1; do sleep 1; done
docker cp "$entry/bench.sh" "$name":/bench.sh
out=$(for d in 384 1536; do for s in 1 10; do docker exec "$name" bash /bench.sh $d buffers $s; done; done); echo "$out"

echo "-- STORAGE MAIN also accepts vectors wider than a page (PLAIN would not):"
docker exec "$name" psql -U postgres -v ON_ERROR_STOP=1 -qtAX -c "CREATE TABLE w (e vector(3072)); ALTER TABLE w ALTER COLUMN e SET STORAGE MAIN; INSERT INTO w SELECT array_fill(0.5::real, ARRAY[3072])::vector; SELECT 'inserted 3072-dimension row: ' || count(*) FROM w"

if [[ "${1:-}" == measure ]]; then
  for d in 384 1536; do for s in 1 10; do docker exec "$name" bash /bench.sh $d time $s; done; done
fi

# Pages touched = shared hit + read. Works when every MAIN lookup touches less than half the pages of the same lookup today.
echo "$out" | awk '/lookup:/ { line = $0; sub(/.*lookup: Buffers: shared /, "", line); sub(/ \(.*/, "", line); total = 0; k = split(line, part, " ")
  for (i = 1; i <= k; i++) if (part[i] ~ /^(hit|read)=/) { v = part[i]; sub(/.*=/, "", v); total += v }
  key = $1 " " $2; if ($0 ~ /today/) before[key] = total; else { n++; printf "%s: %d -> %d pages (%.1fx fewer)\n", key, before[key], total, before[key] / total; if (total * 2 >= before[key]) bad = 1 } }
  END { print (n == 4 && !bad) ? "RESULT: SPIKE WORKS" : "RESULT: SPIKE FAILS" }'
