# ADR 0014: The store contract is asynchronous

**What this is:** the decision to make `ISemdisStore` asynchronous, to let a store provider build every result and entry it returns, and to share the exact-match normalizer and the embedding checks across stores. Read it before you build a storage provider or change how the facade or the chat middleware calls the store.

- **Status:** Accepted. Ships in `0.1.0-preview.2` as a breaking change; `0.1.0-preview.1` has the synchronous contract.

## Context

`0.1.0-preview.1` shipped `ISemdisStore` as a synchronous contract shaped by the in-memory engine: every member returned its result directly, embeddings arrived as `ReadOnlySpan<float>`, and no member took a `CancellationToken`. A store backed by a network database (PostgreSQL with pgvector is next) could only implement it by blocking a thread on every call, and could not stop work when the caller gave up. The chat middleware worked around this with a `Sync(...)` helper that measured a lookup only after it returned, and ran `TryStore` on `Task.Run`.

Three more gaps stopped a provider before it wrote any SQL ([storage providers](../extending/storage-providers.md#gaps-in-the-repo-today)):

- `StoreResult` and `CacheEntryTooLargeException(long, long)` had only `internal` constructors, so a provider could not report a stored entry, a stale scope or an oversized entry.
- `CacheEntry` had one public constructor, and it demanded the in-memory store's bookkeeping: a canonical key, a normalized `float[]`, a monotonic expiry timestamp and an estimated size.
- The question normalizer that builds exact-match keys and the embedding validation lived in `Semdis.InMemory`, so a provider would have to copy them and could drift from the in-memory store.

The engine in `src/Semdis.InMemory` is frozen ([ADR 0007](0007-core-engine-frozen-until-redesign.md)). The owner approved touching it for interface adaptation only.

## Decision

- **`ISemdisStore` is asynchronous.** Every operation returns a `ValueTask`, takes embeddings as `ReadOnlyMemory<float>` and ends with `CancellationToken cancellationToken = default`: `StoreAsync`, `TryStoreAsync`, `FindExactAsync`, `FindSimilarAsync` (one member; a `null` threshold means the store's default), `GetScopeVersionAsync`, `RemoveAsync(CacheScope, Guid)`, `RemoveScopeAsync`, `RemoveByTagAsync` and `CompactAsync`. `Count` and `EstimatedBytes` became `GetStatsAsync`, which returns a `StoreStats` (entry count and estimated bytes; a remote store may return approximations). `SimilarityThreshold` stays a synchronous property, because it is configuration, not data.
- **The scoped remove is the only remove on the contract.** The unscoped `Remove(Guid)` was a store-wide admin call that a scope handle must never reach; `InMemoryStore` keeps it as its own method.
- **`ValueTask`, not `Task`.** The in-memory store completes every call synchronously, and a completed `ValueTask` allocates nothing, so the hot paths stay allocation-free (checked by `ComponentAllocationTests` and the facade's exact-hit test).
- **`InMemoryStore` keeps its synchronous, span-based methods** as its own concrete API (the benchmarks and the allocation guarantees use them) and implements the async contract in a separate file, `InMemoryStore.Async.cs`. Each async member checks its token, calls the synchronous method of the same name and returns a completed `ValueTask`. The engine logic did not change.
- **A provider can build every outcome.** `StoreResult` has static factories `Stored`, `Replaced`, `RejectedTooLarge` and `RejectedStaleScope`. `StoreStatus` gained `None = -1`, the status of `default(StoreResult)`, so a default result never reads as a success (a provider that forgets to set a result reports nothing, not a store). Adding a member below zero renumbers nothing. `CacheEntryTooLargeException(long, long)` is public.
- **`CacheEntry` has a provider constructor** `(id, scope, question, response, tags, expiresAt)` that needs no in-memory bookkeeping. Such an entry has an empty `Embedding`, `EstimatedBytes` of `0` and the default in-memory bookkeeping. Its tags follow the engine's rules: checked like `CacheEntryOptions.Validate` and de-duplicated ordinally, keeping the first, so a provider passes the kit without its own de-duplication. The engine constructor with the bookkeeping is now `internal`.
- **A storage key for plain-equality stores.** `IQuestionNormalizer.GetStorageKey(question)` returns a key that is equal for two questions exactly when the normalizer's `KeyComparer` says their canonical forms are equal, so a database can compare it with `=`. For `Normalized` and `Ordinal` it is the canonical form. For `NormalizedIgnoreCase` the canonical key keeps its case and equality comes from `StringComparer.OrdinalIgnoreCase`, which neither `ToUpperInvariant` nor SQL `upper()` reproduces (for example, `ToUpperInvariant` turns U+017F and U+0131 into ASCII, and ordinal ignore-case does not). So `QuestionNormalizerBase` folds each character, and each surrogate pair as one, to its invariant uppercase form only when ordinal ignore-case comparison itself calls the two equal. A test checks the "equal exactly when" property over every code point against its case variants, pairwise over Latin, Greek, Cyrillic, Armenian, Georgian, Cherokee, Glagolitic, Deseret and other blocks, and over the normalizer corpus; no difference was found. A normalizer with any other comparer must override `GetStorageKey`; the base throws `NotSupportedException`.
- **`GetOrCreateAsync` never loses a paid answer.** Once the factory has returned, the answer is always returned: it is stored with `CancellationToken.None`, and a store failure (anything but `OutOfMemoryException` and `InsufficientExecutionStackException`) is ignored, so the answer is only not cached. On `main` before this change a cancellation after the factory was ignored by the synchronous store; with the async contract it would have thrown after the model call was paid for, and a dropped database connection would fail the whole call. `SetAsync` still throws a store failure, because storing is what its caller asked for.
- **A supplied scope version is not read again.** `SetAsync` and `GetOrCreateAsync` use `CacheEntryOptions.ExpectedScopeVersion` when the caller supplies it (the chat middleware's admission always does) and only otherwise ask the store, which saves one database round trip per admission.
- **Shared helpers live in `Semdis.Abstractions`.** The normalizers (`UnicodeQuestionNormalizer`, `OrdinalQuestionNormalizer`), `QuestionNormalizerFactory`, `IQuestionNormalizerFactory` and the canonical-key code (`QuestionKey`, internal) moved unchanged from `Semdis.InMemory` to `Semdis.Abstractions.Matching` and `Semdis.Abstractions.Interfaces`. `EmbeddingValidator` moved to `Semdis.Abstractions.Embeddings` and is now public: `GetValidatedNorm` rejects a wrong length, NaN, infinity and a zero or subnormal norm with the same messages, and `CreateNormalizedCopy` returns the unit-length copy the in-memory store keeps.
- **The facade passes the caller's token everywhere.** `ISemdisScopedCache.ScopeVersion` became `GetScopeVersionAsync(CancellationToken)`. `RemoveAsync`, `RemoveByTagAsync`, `InvalidateScopeAsync` and `CompactAsync` used to ignore their token; now they pass it to the store. `SetAsync` and `GetOrCreateAsync` still read the scope version before any other awaited work.
- **The chat middleware only awaits.** It awaits the async members inside its existing stages. The lookup deadline is still detective (the elapsed time is compared after the call), and admission still runs the store on `Task.Run`. Pre-empting a slow store call is follow-up work. (Superseded: the middleware now cancels store calls at their stage deadlines, see the addendum.)

## Consequences

- Every implementer of `ISemdisStore` or `ISemdisScopedCache` outside this repository must be rewritten. The package is a preview, and [STABILITY.md](../../STABILITY.md) allows this; the change is listed under **Changed** in the [changelog](../../CHANGELOG.md).
- The conformance kit (`Semdis.Testing`) is asynchronous: its tests return `Task`, its helper is `PutAsync`, and every store call gets the test's cancellation token. A provider's kit class needs no change beyond the new contract.
- Code that called `ISemdisStore` with a span now passes a `ReadOnlyMemory<float>` (an array converts implicitly). Code that holds an `InMemoryStore` can keep calling the synchronous methods.
- Code that referenced `Semdis.InMemory.Matching` or `Semdis.InMemory.Interfaces.IQuestionNormalizerFactory` changes its `using` to `Semdis.Abstractions.Matching` or `Semdis.Abstractions.Interfaces`.
- `Semdis.Abstractions` now depends on `System.Numerics.Tensors`, which the validator uses (it already came with `Semdis.InMemory`). The dependency is kept on purpose: `TensorPrimitives.SumOfSquares` and `Divide` are what the engine uses, and only the same arithmetic gives every store the same norm, the same accept-or-reject decision at the subnormal edge and the same unit vector, bit for bit.
- `CacheEntry` keeps its in-memory members (`IsReferenced`, `MarkReferenced`, `TryClearReferenced`, `IsRemoved`, `EstimatedBytes`). They are documented as in-memory only. Splitting them out would change the engine, so it waits for the redesign.
- In the conformance kit, the editorconfig switches off `VSTHRD200` (no `Async` suffix on test names) and `CA2007` (xUnit forbids `ConfigureAwait(false)` in tests) for `src/Semdis.Testing/Conformance/*.cs` only.

Not decided:

- **Distributed scope versions.** Scope versions are still per process in the in-memory store. How a database store keeps a version that never goes backwards across processes is up to the provider and is not designed here.
- **Choosing a store from configuration.** A store is still chosen in code (`UseStore`).
- **The engine redesign** ([ADR 0007](0007-core-engine-frozen-until-redesign.md)), which may change `CacheEntry` and the in-memory members again.
- **Pre-empting deadlines in the chat middleware**, now that a store call can be cancelled. (Decided later, see the addendum.)

## Addendum (2026-12-21): store-stage deadlines in the chat middleware

The decision "The chat middleware only awaits" above describes the first step. The middleware now cancels store calls at their deadlines:

- Each store stage (exact lookup, semantic lookup, admission) passes the store a token that is cancelled at the stage deadline. A call that goes asynchronous is raced against the deadline. When the deadline wins, the middleware stops waiting and cancels the token, even if the store ignores it. The token is released only once the call ends, and a late fault is observed.
- The scope version is read inside the exact stage, before the exact lookup, under `Timeouts.ExactLookup`. With a database store that one timeout covers two round trips. A failed version read is reported as `CacheUnavailable` with stage `exact` and reason `error`.
- A call that completes synchronously, like the in-memory store's, still cannot be cut short. A store that blocks its thread is bounded only by the probe-level wait. A lookup that completes after its deadline is counted as a timeout and its result discarded (event 2008, `SlowSyncLookup`, keeps its id and name).
- An admission write runs on the thread pool and gets its own token, not linked to the caller's, cancelled at the `Admission` deadline or when the caller cancels.
- A cache with no engine (the degraded path) runs its lookup under one combined deadline, raced the same way.

## Related

- [ADR 0007: the core engine is frozen](0007-core-engine-frozen-until-redesign.md)
- [ADR 0011: store factory and capabilities](0011-store-factory-and-capabilities.md)
- [Storage providers](../extending/storage-providers.md)
- [Testing](../engineering/testing.md)
- [Decisions index](README.md)
