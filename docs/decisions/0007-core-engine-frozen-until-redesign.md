# ADR 0007: The core in-memory engine is frozen until a redesign

**What this is:** the decision to leave the logic of `Semdis.InMemory` alone, apart from mechanical changes, until the owner redesigns it. Read it before you "improve" `InMemoryStore.cs` or satisfy a linter by rewriting engine code.

- **Status:** Accepted, with the redesign itself **planned and not yet specified**. The commits record the freeze: `4762f2a` says "No cache logic changes: engine files only get namespaces, extracted constants with identical values, unsealing and base-class overrides", and `d4202c7` says "No changes under src/Semdis.InMemory". The `.editorconfig` states it directly.

## Context

The engine is the part of Semdis with the strictest promises: thread-safe (one reader-writer lock per scope), allocation-free lookups, strict isolation, never returning an expired or wrong answer even if a component fails. It was built carefully in phases 0 and 1 (`8db3e85`, `7569e69`) and has the densest test suite. The owner plans to redesign it so it can sit behind many stores and index algorithms. Small unplanned edits now would be wasted, and could break guarantees that tests only partly cover.

## Decision

- Do not change engine logic in `src/Semdis.InMemory` until the redesign. Allowed: namespace moves, constants extraction with identical values, unsealing, base-class overrides (what the restructure did).
- When an analyzer flags engine code, **configure that rule off for the file with a reason** instead of rewriting. The existing examples are in `.editorconfig`: `InMemoryStore.cs` (`S3267`, `S1121`, some ReSharper rules) and `QuestionKey.cs`. The comment there reads: "rewriting these would change engine logic or structure, which is frozen until the planned engine redesign."
- New behaviour goes **around** the engine (the `Semdis` facade, the chat middleware, new components behind the existing interfaces), not inside it.
- The contracts in `Semdis.Abstractions` (`ISemdisStore`, `ISemdisCacheEngine`, the component interfaces) are the stable seam. The component interfaces are `[Experimental("SEMDIS001")]` until 1.0, so they can still change when the redesign lands.

## Consequences

- Some lint suppressions stay in place on purpose. They are a list of "things to look at when we redesign".
- Bugs in the engine are the exception: raise them with the owner first.
- Documentation of the engine ([components: cache engine](../components/cache-engine/README.md)) describes the code as it is today and will need a rewrite after the redesign.
- Provider work (databases, new index algorithms) should target the interfaces, not the internals of `InMemoryStore`.
- What the redesign will look like is **not decided or documented anywhere in the repository**.

> **PLANNED - not built yet:** the engine redesign. Do not treat anything in this docs section as a design for it.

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
