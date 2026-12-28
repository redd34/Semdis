# ADR 0007: The in-memory engine changes in small, measured steps

**What this is:** how the logic of `Semdis.InMemory` may change. Until 2026-12-24 it was frozen until a redesign. Read it before you "improve" `InMemoryStore.cs` or satisfy a linter by rewriting engine code.

- **Status:** Accepted. **Amended 2026-12-24:** the freeze is lifted. The rest of this record is the history of the freeze.

## Amendment of 2026-12-24

The redesign was proposed as five small steps in [issue 42](https://github.com/redd34/Semdis/issues/42). Step 1 and half of step 4 are done, the rest is open.

| Step | State |
|---|---|
| 1. Faster scan | Done as the opt-in two-step index ([ADR 0018](0018-two-step-index-is-opt-in-and-exact.md)). For very large scopes there is also the opt-in HNSW index ([ADR 0031](0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md)) |
| 2. Better match checks: several candidates, outside the lock, with the question text | The store can return several candidates (the fourth change below), so a caller can check them outside the lock with the question text. The chat middleware does that in Serve mode with `MaxCandidates` ([ADR 0012](0012-serve-mode.md#amendment-of-2026-12-28-more-than-one-match-and-a-refused-semantic-hit)). `IMatchGuard` still runs under the lock |
| 3. Scans that do not block writers | Open. Measure again first |
| 4. Exact entry limits and capacity for each tenant | Capacity for each tenant is done, as an opt-in cap ([ADR 0030](0030-a-tenant-share-is-a-cap-not-a-reservation.md)). Limits that are exact under concurrent writes are open |
| 5. Smaller contracts: in-memory bookkeeping out of `CacheEntry` | Open. It should land before 1.0 |

The engine may now change under these rules:

- **One small change at a time**, for a reason written down here or in a record of its own. Not to satisfy a linter.
- The existing engine tests and the conformance kit pass unchanged, unless the change is to a contract.
- **Numbers from before and after** for lookups and writes. Lookups stay free of allocations.
- Each of the steps 2 to 5 is agreed with the owner before it is built.

First change under these rules: **sources count** ([ADR 0025](0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md)). `InMemoryStore.TryStore` adds the size of an answer's sources to the estimate, and drops them when `InMemoryStoreOptions.KeepSources` is off; `NormalizeTags` counts the tags of sources apart from the caller's. Locking, eviction and lookups are unchanged. On an Apple M4 Max with 1,000 entries of 384 dimensions, an exact hit takes about 50 ns and a semantic lookup about 37 microseconds, both as before. A replacing write of about 600 ns takes 10 to 25 ns longer (2 to 4%). Allocations are the same.

Second change: **a tag index** (first half of [issue 28](https://github.com/redd34/Semdis/issues/28)). `RemoveByTag` compared the tags of every entry of the scope under the write lock. Each partition now keeps its entries by tag (`TagIndex`), so the cost follows the number of entries removed. `RemoveBySourceAsync` gains too, because a source is a tag. What a removal does is unchanged: ordinal comparison, one scope, a new version even without a match, and the vector index called first. Locking, eviction and lookups are unchanged too.

| Apple M1 Pro, 384 dimensions | Before | After |
|---|---:|---:|
| Remove a tag of 10 entries, scope of 10,000 | 47 µs | 3 µs |
| Remove a tag of 10 entries, scope of 100,000 | 1.3 ms | 5 µs |
| Replacing write, no tags | 0.84 µs | 0.85 µs |
| Replacing write, one tag that all entries share | 0.91 µs | 1.03 µs |
| Replacing write, five tags of its own | 0.99 µs | 1.30 µs |
| Exact hit | 73 ns | 71 ns |
| Semantic lookup, 1,000 entries | 81 µs | 81 µs |

These are the best of 5 to 8 runs of each version, taken in turns on a machine that was busy with other work, so small differences mean nothing. Lookups still allocate nothing, and so do entries without tags in the index.

**Removing a large part of a scope by tag is slower than before**, because each removed entry also leaves the index. How much depends on the share of the scope that has the tag, and on how many other entries have tags, because the old scan had to compare those too. The two versions were as fast as each other somewhere between 20% and 50% of the scope when only the removed entries had a tag, and at just under 20% when every entry had one more tag, shared by ten entries:

| Share of the scope removed | 10,000 entries, only those tagged | 10,000 entries, all tagged | 100,000 entries, only those tagged | 100,000 entries, all tagged |
|---|---:|---:|---:|---:|
| 1% | 0.27 → 0.07 ms | 0.54 → 0.09 ms | 4.4 → 0.9 ms | 8.9 → 1.0 ms |
| 5% | 0.49 → 0.26 ms | 0.68 → 0.33 ms | 6.5 → 3.7 ms | 10.6 → 4.5 ms |
| 10% | 0.59 → 0.39 ms | 0.84 → 0.62 ms | 8.7 → 5.0 ms | 12.2 → 9.1 ms |
| 20% | 0.78 → 0.69 ms | 0.93 → 0.97 ms | 11.8 → 9.1 ms | 14.8 → 15.4 ms |
| 50% | 1.1 → 1.3 ms | 1.3 → 2.1 ms | 19.3 → 21.8 ms | 23.1 → 38.8 ms |

These are a separate run on the same busy machine: one removal from each freshly filled store, the best of 48 (10,000 entries) or 12 (100,000 entries) for each version, in four processes each, taken in turns. We accept the slower large removals, because the scan made every small removal hold up the whole scope.

**The size estimate counts the index**, so that `MaxBytes` still bounds the memory. A tag takes about 35 to 80 bytes in the index for each entry, or about 115 when exactly two entries share the tag. Each source of an answer is a tag too. The estimate now adds 80 bytes for each tag, because an entry is measured before the index knows how many others share it. So a cache with `MaxBytes` holds fewer entries with tags than before; entries without tags count as before. This changed two sizes that the tests pin.

| 10,000 entries, 384 dimensions, short texts | Measured before | Measured after | Estimate before | Estimate now |
|---|---:|---:|---:|---:|
| No tags | 1,919 | 1,919 | 1,904 | 1,904 |
| 1 tag that ten entries share | 2,015 | 2,066 | 2,000 | 2,080 |
| 5 tags of its own | 2,243 | 2,454 | 2,228 | 2,628 |
| 5 tags, each shared by two entries | 2,239 | 2,780 | 2,224 | 2,624 |
| 16 tags of its own | 2,854 | 3,763 | 2,840 | 4,120 |
| 16 tags, each shared by two entries | 2,846 | 4,692 | 2,831 | 4,111 |

Third change (2026-12-28): **a removal by tag lets lookups run in between.** `RemoveByTag` held the write lock of the scope until the last entry was gone, which took seconds with an HNSW index. It now gives the lock up about every 5 ms and lets the waiting lookups in before it goes on. The limit is a time, not a number of entries: a removal costs 0.2 µs with one index and 0.15 ms with another. Giving up the lock is not enough, because the same thread got it again before the waiting ones woke up. The version changes before the first removal and each time the lock is held, so an answer whose computation began before the removal ended is still not saved. Lookups can now see a removal half done. The code for lookups and other writes is unchanged. See the [numbers](../engineering/benchmarks.md#hnsw-index).

Fourth change (2026-12-28): **a lookup can return several candidates**, the first part of step 2. `FindCandidates` returns the best few entries, best first, and `IVectorIndex.FindBest` finds them. Each one passes the checks of the single match: the slot, the score, the expiry and the match guard. The code of `FindSimilar` and `TryFindBest` is unchanged, and so is the time of a lookup:

| Apple M1 Pro, 10,000 entries, 1536 dimensions | Before, two runs | After, two runs |
|---|---:|---:|
| Flat scan, hit | 4.18 / 4.18 ms | 4.17 / 4.16 ms |
| Flat scan, miss | 4.17 / 4.17 ms | 4.17 / 4.16 ms |
| Two-step index, hit | 161 / 157 µs | 158 / 162 µs |
| Two-step index, miss | 157 / 159 µs | 159 / 160 µs |

These are the medians of `SemanticLookupBenchmarks` (short job), each version in turns, on a machine that was busy with other work. A lookup still allocates nothing. Writes were not measured, because none of their code changed.

- **It is a member with a default, not a capability.** `ISemdisStore.FindCandidatesAsync` returns the one result of `FindSimilarAsync` unless a store implements it. So a decorator that does not know the member still makes its own checks, where a separate interface would have let a caller go around it.
- **A near miss needs no idea of its own.** The caller asks with a lower threshold and compares the scores. A near miss does not count as a use of the entry, so it does not keep it in a full cache, and the metrics count it as a miss.
- **The flat scan finds them in one pass; the other indexes search once for each.** In the same scope, with a quick timer instead of the benchmark project, one, three and eight candidates took 5.1 ms each with the flat scan, and 0.17, 0.49 and 1.3 ms with the two-step index. The scope's read lock is held for all of it, so writes there wait longer. We accept that, because only callers that ask for several pay, and one search for all of them can be added to an index later without a change to the contract.

## Context

The engine is the part of Semdis with the strictest promises: thread-safe (one reader-writer lock per scope), allocation-free lookups, strict isolation, never returning an expired or wrong answer even if a component fails. It was built carefully in phases 0 and 1 (`8db3e85`, `7569e69`) and has the densest test suite. The owner plans to redesign it so it can sit behind many stores and index algorithms. Small unplanned edits now would be wasted, and could break guarantees that tests only partly cover.

## Decision

- (Until the amendment above.) Do not change engine logic in `src/Semdis.InMemory` until the redesign. Allowed: namespace moves, constants extraction with identical values, unsealing, base-class overrides (what the restructure did).
- When an analyzer flags engine code, **configure that rule off for the file with a reason** instead of rewriting. The existing examples are in `.editorconfig`: `InMemoryStore.cs` (`S3267`, `S1121`, some ReSharper rules) and `QuestionKey.cs`. The comment there reads: "rewriting these would change engine logic or structure, which is frozen until the planned engine redesign."
- New behaviour goes **around** the engine (the `Semdis` facade, the chat middleware, new components behind the existing interfaces), not inside it.
- The contracts in `Semdis.Abstractions` (`ISemdisStore`, `ISemdisCacheEngine`, the component interfaces) are the stable seam. The component interfaces are `[Experimental("SEMDIS001")]`, so they can still change when the redesign lands. [ADR 0028](0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md) says which of them lose the marker, and when.

## Consequences

- Some lint suppressions stay in place on purpose. They are a list of "things to look at when we redesign".
- Bugs in the engine are the exception: raise them with the owner first.
- Documentation of the engine ([components: cache engine](../components/cache-engine/README.md)) describes the code as it is today and will need a rewrite after the redesign.
- Provider work (databases, new index algorithms) should target the interfaces, not the internals of `InMemoryStore`.

## Exceptions

Engine bugs go to the owner first. These targeted changes were approved by the owner as exceptions to the freeze; nothing else in the engine changed with them.

- **2026-12-21, scoped remove.** `InMemoryStore.Remove(CacheScope, Guid)` was added so the scope handle's `RemoveAsync` can no longer remove, and bump the version of, another tenant's entry by id. It checks the entry's scope and then calls the existing `Remove(Guid)`; the locking is unchanged.
- **2026-12-21, per-scope version record.** Invalidating a scope with no partition (and dropping an empty partition) used to raise the cache-wide version floor, so one tenant's routine invalidation rejected every other tenant's in-flight first write. `InMemoryStore` now records the version for that scope alone in a bounded map (`AbsentScopeVersionCap`) under `_partitionGate`, and falls back to raising the floor when the map is full. A stale write to a scope with no partition is now rejected before a partition is created. The lock order and the plug-in rules are unchanged.
- **2026-12-21, async store contract (interface adaptation only).** For [ADR 0014](0014-async-store-contract.md), `InMemoryStore` became `partial` and implements the asynchronous `ISemdisStore` in a new file, `InMemoryStore.Async.cs`, whose members check the token and call the existing synchronous methods. The question normalizers, `QuestionKey` and `EmbeddingValidator` moved unchanged to `Semdis.Abstractions` (namespace moves and constants with identical values); `InMemoryStore.cs` only changed its `using` directives and its class declaration. The engine constructor of `CacheEntry` became `internal`. No engine logic changed.
- **2026-12-22, removed entries are released at once.** `ClockEvictionPolicy` and `ExpiryTracker` held removed entries, with their answers and vectors, until a rebuild, so memory was not bounded by `MaxBytes` and invalidated data stayed reachable. Both now hold a small box per entry that `InMemoryStore` empties when it unlinks the entry. Eviction order, expiry, locking and the public API are unchanged.

## Related

- [Engineering overview](../engineering/README.md#the-owners-rules)
- [Quality tools: scoped rules](../engineering/quality-tools.md#rules-that-are-switched-off-and-why)
- [ADR 0003](0003-public-types-behind-interfaces-with-base-classes.md)
- [Decisions index](README.md)
