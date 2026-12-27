# ADR 0031: The HNSW index is opt-in, and removes entries from its graph at once

**What this is:** the decision to add an approximate vector index to the in-memory store for very large scopes, and how it removes entries. Read it before you change `HnswVectorIndex` or its graph, or make an approximate index the default.

- **Status:** Accepted.

## Context

The flat scan and the [two-step index](0018-two-step-index-is-opt-in-and-exact.md) are exact, and both take longer the more entries a scope has. With 100,000 made-up vectors of 384 dimensions in one scope that is about 7.4 ms and 0.85 ms for each lookup on an Apple M1 Pro. [Issue 28](https://github.com/redd34/Semdis/issues/28) asks for an index whose lookup time hardly grows.

HNSW (hierarchical navigable small world) does that: it links each vector to some near ones, and a lookup follows the links. Two things make it hard here:

- A cache changes all the time. Most HNSW indexes only mark a removed vector and rebuild the graph now and then. In a full cache every write removes an entry, so the marks would pile up, and a rebuild would hold the write lock for many seconds.
- The best match can be missed.

## Decision

- **Opt-in** through `UseHnswIndex()`. The flat scan stays the default, and the two-step index stays the one we recommend first.
- **A miss is the only thing that can differ.** The score of what a lookup returns is computed like in the flat scan, and compared with the same threshold. A missed match costs a call to the model. It never gives a wrong answer.
- **A removed entry leaves the graph at once.** Links always exist in both directions, so a removal finds every link to the entry. Its neighbours are then linked to each other, with the same rule as for a new entry.
- **No entry gets lost.** A link is given up only when its two ends stay connected in another way. So after every change each entry can be reached from every other. The tests check this.
- **Entries with the same vector share one place in the graph.** Otherwise a lookup near many copies of one vector sees only the copies.
- **Expired entries are walked through, but do not count** towards the entries a lookup collects, so they cannot hide a live match. When a lookup has met more than one expired entry for every 8 in the scope, it gives up on the graph and scans.
- **Small scopes are scanned.** The graph starts at `MinEntries` (10,000). From there each write links four entries until the graph is complete, and lookups scan until then. No write pays for the whole graph.
- **If memory runs out while linking, the graph is dropped** and lookups scan. The write does not fail.

The defaults (`MaxLinks` 16, `BuildCandidates` 100, `SearchCandidates` 64) come from measurements with 25,400 stored and 2,000 other questions. With them no match at 0.80 or higher was missed, also after 60,000 entries had been removed and added again. With `SearchCandidates` 32 one of 919 was. With `MaxLinks` 4 more were, so the lowest value allowed is 8.

Rejected: marks for removed entries with a rebuild (see above), links in one direction (a removal would have to search for the links to an entry), and using the two-step index below `MinEntries` (two copies of the settings for scopes where a scan takes less than a millisecond).

## Consequences

- Writes are slower: about 0.4 ms for an insert, against about 1 microsecond with the two-step index. It happens under the write lock of the scope, so lookups there wait for it.
- **Removing many entries at once blocks lookups for long.** The store removes the entries of a tag or a source under one write lock, and each removal repairs the graph: 14,000 of 28,000 entries took 2 seconds, and 50,000 of 100,000 made-up ones 8 seconds. That is the pause we did not want from a rebuild, but only for an application that removes so much at once. Removing a whole scope is not affected, because it drops the graph. The two-step index has no such cost.
- At about 30,000 entries it is about as fast as the two-step index, which is exact. At 100,000 made-up vectors it is about 3.5x faster. Larger scopes, and 100,000 real questions, are not measured. See [when to use which](../extending/indexes-and-algorithms.md#which-index-to-choose) and the [numbers](../engineering/benchmarks.md#hnsw-index).
- A lookup in a scope where most entries have expired takes up to about 1.5 times as long as the flat scan. Without giving up it was 7 times. Writes and the [sweeper](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer) remove expired entries.
- It uses 212 bytes per entry with the default settings, which count against `MaxBytes`.
- The store did not change. `InMemoryStore` sees one more `IVectorIndexFactory`.
- **Not measured on x64.**

## Related

- [ADR 0007: the engine changes in small, measured steps](0007-core-engine-frozen-until-redesign.md)
- [ADR 0018: the two-step index is opt-in and exact](0018-two-step-index-is-opt-in-and-exact.md)
- [Indexes and algorithms](../extending/indexes-and-algorithms.md#the-hnsw-index)
- [Configuration](../components/configuration/README.md#hnswindexoptions)
- [Decisions index](README.md)
