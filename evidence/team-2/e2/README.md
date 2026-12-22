# PostgreSQL store: keep vectors in the row, so a lookup reads 3 to 13 times fewer pages

**Kind:** idea (speed). **Size:** S. **Needs an engine decision:** no (PostgreSQL package only).

## Problem
An exact-by-default semantic lookup (ADR 0015) reads every vector of the scope. pgvector's `vector` type defaults to
EXTERNAL storage, so once a row passes about 2 kB the vector moves to the TOAST table, and every row of the scan costs
an extra index descent and chunk reads. The docs note that vectors go out of line
(`docs/extending/storage-providers.md`, under the latency table) but the DDL does nothing about it
(`src/Semdis.Storage.PostgreSql/Constants/PostgreSqlConstants.cs`, `CreateEntries`).

## Who it affects
PostgreSQL users. At 1,536 dimensions every row is affected. At 384 dimensions, rows whose question and answer push them
past about 2 kB (the spike uses 1,280-character answers). Very short answers at 384 dimensions already stay inline.

## Proposal
One line after `CREATE TABLE`: `ALTER TABLE ... ALTER COLUMN embedding SET STORAGE MAIN`. MAIN keeps the vector in the
row when it fits a page and still moves it out when it does not, so 3,072 dimensions keep working (PLAIN would fail).
The answer text moves out instead, and is only read for the winning row.
`change.patch` makes the change in the store. With it, `Semdis.Storage.PostgreSql.Tests` gave 112 total, 0 failed,
4 skipped (the size-limit and capability tests that are always skipped).

## Evidence
`./run.sh` starts its own pgvector 1.0.0 / PostgreSQL 18 container and compares two tables with identical rows that
differ only in that setting, using the store's exact-search SQL. Pages = shared hit + read from
`EXPLAIN (ANALYZE, BUFFERS, TIMING OFF)`. Page counts do not depend on machine load. The winner row is the same in both.
Table size is about unchanged, and so is the number of pages `count(*)` touches.

## Public API impact
None. The documented DDL gains one line.

## Risks
- New rows only. Existing rows move inline when they are replaced. The patch runs the ALTER only when the store is
  creating missing objects, so existing tables need the line run by hand (it takes a brief exclusive lock).
- The heap gets larger (the TOAST table gets smaller). At 1,536 dimensions it is one row per page. Anything that
  scans the heap itself, and the cache hit ratio on a small server, should be checked under real memory limits.
- Write cost, WAL volume and vacuum time were not measured.

## Smallest first step
Apply `change.patch`, add the line to the documented DDL, re-measure the latency table in the docs.

## Speed claim (unmeasured)
Lookup latency in large scopes drops roughly in line with the pages touched, at least 2x in the spike's setups.
`./run.sh measure` runs pgbench on both tables, with and without parallel workers. Run it alone.

## Not tested
Cold OS cache, data larger than memory, the HNSW path (`UseHnswIndex`), PostgreSQL older than 18, managed services.
