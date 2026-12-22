#!/usr/bin/env bash
# Runs inside the throwaway container. $1 = dimensions, $2 = "buffers" or "time", $3 = number of scopes sharing the table.
set -euo pipefail
db=b$1_$3; dims=$1 mode=buffers scopes=$3 rows=$((scopes == 1 ? 10000 : 20000))
q() { psql -U postgres -d $db -v ON_ERROR_STOP=1 -qtAX "$@"; }
export PGOPTIONS="-c client_min_messages=warning"
q -c "CREATE EXTENSION IF NOT EXISTS vector" -c "DROP TABLE IF EXISTS d, m"
for t in d m; do
  # The store's own DDL (Sql.CreateEntries and its unique key). "m" adds the proposed one line.
  q -c "CREATE TABLE $t (id uuid NOT NULL, scope text NOT NULL, key_hash bytea NOT NULL, question text NOT NULL, response text NOT NULL,
        embedding vector($dims) NOT NULL, tags text[] NOT NULL, expires_at timestamptz, created_at timestamptz NOT NULL,
        CONSTRAINT ${t}_pkey PRIMARY KEY (id), CONSTRAINT ${t}_key UNIQUE (scope, key_hash))"
done
q -c "ALTER TABLE m ALTER COLUMN embedding SET STORAGE MAIN"
# Synthetic rows spread evenly over the scopes, each with a random vector and a 1,280-character answer.
q <<SQL
SELECT setseed(0.42) \g /dev/null
INSERT INTO d SELECT gen_random_uuid(), 'sha256:scope' || (i % $scopes), sha256(i::text::bytea), 'question ' || i,
  (SELECT string_agg(md5(i::text || n), '') FROM generate_series(1, 40) n),
  (SELECT array_agg((random() - 0.5)::real) FROM generate_series(1, $dims + 0 * i))::vector, '{}', NULL, now()
FROM generate_series(1, $rows) i;
INSERT INTO m SELECT * FROM d;
VACUUM ANALYZE d; VACUUM ANALYZE m;
SQL
query=$(q -c "SELECT setseed(0.7); SELECT array_agg((random() - 0.5)::real) FROM generate_series(1, $dims)" | tail -1)
for t in d m; do
  label=$([[ $t == d ]] && echo "today (EXTERNAL)" || echo "STORAGE MAIN    ")
  # Sql.FindSimilar, unchanged.
  sql="SELECT id, question, response, tags, expires_at, -(embedding <#> '$query'::real[]::vector) FROM $t WHERE scope = 'sha256:scope0' AND (expires_at IS NULL OR expires_at > now()) ORDER BY -(embedding <#> '$query'::real[]::vector) DESC LIMIT 1"
  if [[ $mode == buffers ]]; then
    plan=$(q -c "$sql" >/dev/null; q -c "EXPLAIN (ANALYZE, BUFFERS, TIMING OFF, SUMMARY OFF, COSTS OFF) $sql")
    buffers=$(echo "$plan" | grep -m1 'Buffers:' | sed 's/^ *//')
    scan=$(echo "$plan" | grep -oE '(Parallel )?(Seq Scan|Bitmap Heap Scan|Index Scan)' | head -1)
    size=$(q -c "SELECT pg_size_pretty(pg_table_size('$t'))")
    count=$(q -c "EXPLAIN (ANALYZE, BUFFERS, TIMING OFF, SUMMARY OFF, COSTS OFF) SELECT count(*) FROM $t" | grep -m1 'Buffers:' | sed 's/^ *//')
    winner=$(q -c "SELECT question FROM ($sql) w" )
    echo "$sql;" > /tmp/$db.$t.sql; echo "dims=$dims scopes=$scopes $label | lookup: $buffers ($scan) | table size $size | count(*): $count | winner: $winner"
  else
    echo "$sql;" > /tmp/$t.sql
    for par in 0 2; do
      for round in 1 2; do
        r=$(PGOPTIONS="-c max_parallel_workers_per_gather=$par" pgbench -U postgres -n -c 1 -T 10 -f /tmp/$t.sql postgres | grep 'latency average')
        echo "dims=$dims scopes=$scopes $label parallel=$par round=$round $r"
      done
    done
  fi
done
