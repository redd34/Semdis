# ADR 0007: The in-memory engine changes in small, measured steps

**What this is:** how the logic of `Semdis.InMemory` may change. Until 2026-12-24 it was frozen until a redesign. Read it before you "improve" `InMemoryStore.cs` or satisfy a linter by rewriting engine code.

- **Status:** Accepted. **Amended 2026-12-24:** the freeze is lifted. The rest of this record is the history of the freeze.

## Amendment of 2026-12-24

The redesign was proposed as five small steps in [issue 42](https://github.com/redd34/Semdis/issues/42). Step 1 is done, steps 2 to 5 are open.

| Step | State |
|---|---|
| 1. Faster scan | Done as the opt-in two-step index ([ADR 0018](0018-two-step-index-is-opt-in-and-exact.md)). For very large scopes there is also the opt-in HNSW index ([ADR 0031](0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md)) |
| 2. Better match checks: several candidates, outside the lock, with the question text | Open |
| 3. Scans that do not block writers | Open. Measure again first |
| 4. Exact entry limits and capacity for each tenant | Open ([issue 27](https://github.com/redd34/Semdis/issues/27)) |
| 5. Smaller contracts: in-memory bookkeeping out of `CacheEntry` | Open. It should land before 1.0 |

The engine may now change under these rules:

- **One small change at a time**, for a reason written down here or in a record of its own. Not to satisfy a linter.
- The existing engine tests and the conformance kit pass unchanged, unless the change is to a contract.
- **Numbers from before and after** for lookups and writes. Lookups stay free of allocations.
- Each of the steps 2 to 5 is agreed with the owner before it is built.

First change under these rules: **sources count** ([ADR 0025](0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md)). `InMemoryStore.TryStore` adds the size of an answer's sources to the estimate, and drops them when `InMemoryStoreOptions.KeepSources` is off; `NormalizeTags` counts the tags of sources apart from the caller's. Locking, eviction and lookups are unchanged. On an Apple M4 Max with 1,000 entries of 384 dimensions, an exact hit takes about 50 ns and a semantic lookup about 37 microseconds, both as before. A replacing write of about 600 ns takes 10 to 25 ns longer (2 to 4%). Allocations are the same.

## Context

The engine is the part of Semdis with the strictest promises: thread-safe (one reader-writer lock per scope), allocation-free lookups, strict isolation, never returning an expired or wrong answer even if a component fails. It was built carefully in phases 0 and 1 (`8db3e85`, `7569e69`) and has the densest test suite. The owner plans to redesign it so it can sit behind many stores and index algorithms. Small unplanned edits now would be wasted, and could break guarantees that tests only partly cover.

## Decision

- (Until the amendment above.) Do not change engine logic in `src/Semdis.InMemory` until the redesign. Allowed: namespace moves, constants extraction with identical values, unsealing, base-class overrides (what the restructure did).
- When an analyzer flags engine code, **configure that rule off for the file with a reason** instead of rewriting. The existing examples are in `.editorconfig`: `InMemoryStore.cs` (`S3267`, `S1121`, some ReSharper rules) and `QuestionKey.cs`. The comment there reads: "rewriting these would change engine logic or structure, which is frozen until the planned engine redesign."
- New behaviour goes **around** the engine (the `Semdis` facade, the chat middleware, new components behind the existing interfaces), not inside it.
- The contracts in `Semdis.Abstractions` (`ISemdisStore`, `ISemdisCacheEngine`, the component interfaces) are the stable seam. The component interfaces are `[Experimental("SEMDIS001")]` until 1.0, so they can still change when the redesign lands.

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
