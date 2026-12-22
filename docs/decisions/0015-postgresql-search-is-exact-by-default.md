# ADR 0015: PostgreSQL semantic search is exact by default

**What this is:** the decision to compare every entry of the scope in a semantic lookup in `Semdis.Storage.PostgreSql`, and to make the HNSW index opt-in. Read it before you change the search SQL or add a vector index to a store.

- **Status:** Accepted. `0.1.0-preview.2` has the earlier behaviour.

## Context

`0.1.0-preview.2` created one HNSW index per table, over all scopes. PostgreSQL applies the scope filter while it walks that index, so nearer rows of other scopes use up the walk. The same question asked in many scopes gives identical vectors: with 1,000 such rows in other scopes, 30 of 30 lookups missed a match their own scope held. pgvector's iterative scans were already on, and raising `hnsw.ef_search` and `hnsw.max_scan_tuples` did not help. Scopes per tenant or user make this an ordinary case, and a miss is silent: the caller only pays for another model call.

## Decision

- **A semantic lookup is exact within its scope by default**, and the store creates no HNSW index.
- **The SQL rules the index out, not a planner setting.** An HNSW index can only serve an ascending `ORDER BY` of the bare distance operator. The default query orders by the negated distance, descending (`Sql.FindSimilar` in `src/Semdis.Storage.PostgreSql/Constants/PostgreSqlConstants.cs`): the same order, in a form the index cannot serve. `EXPLAIN` on 107,000 rows with the index present showed no use of it, even with sorts, sequential scans and bitmap scans priced out.
- **`PgVectorStoreOptions.UseHnswIndex` opts in** to the index and to the query that can use it, with the recall limit documented.
- **Existing indexes are left alone.** The store ignores the index preview.2 made and never drops it. [Storage providers](../extending/storage-providers.md#exact-search-and-the-optional-hnsw-index) shows how to drop it.

Rejected: one partial index or partition per scope (scopes are created at run time and can be many), and `SET LOCAL enable_indexscan = off` (it discourages an index rather than forbidding it, and also affects the scope's own index).

## Consequences

- A stored match above the threshold is always found.
- Lookup time grows with the scope: roughly 10 ms for 10,000 rows of 384 dimensions and 56 ms for 50,000, where the index took about 2 ms. 1,536 dimensions took 44 ms and 320 ms. Large scopes can pass the chat middleware's 50 ms semantic timeout.
- Writes no longer maintain an HNSW index in new tables.

## Related

- [Storage providers: PostgreSQL with pgvector](../extending/storage-providers.md#postgresql-with-pgvector)
- [ADR 0005: scope partitions](0005-cache-scope-partitions-and-sha256-fingerprint.md)
- [Decisions index](README.md)
