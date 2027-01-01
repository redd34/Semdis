# ADR 0028: The store provider seam stays experimental until the 1.0 release candidate

**What this is:** the decision on when the marker `[Experimental("SEMDIS001")]` comes off the types a store provider is built on, and what we promise from then on. Read it before you remove the marker, or before you publish a provider of your own.

- **Status:** Accepted.

## Context

A provider project must suppress `SEMDIS001` to build. Seven database stores exist now, so issue #34 asks if the seam is stable enough to drop the marker.

What the changelog and `git log` say about the seam so far:

| Version | Date | What changed for a provider |
|---|---|---|
| `0.1.0-preview.1` | 2026-12-21 | The first version |
| `0.1.0-preview.2` | 2026-12-21 | **Breaking.** `ISemdisStore` became asynchronous (`ed240c2`, [ADR 0014](0014-async-store-contract.md)), `IQuestionNormalizer` got `GetStorageKey` (`cf9953c`), and `IQuestionNormalizerFactory` moved to another package |
| `0.1.0-preview.3` | 2026-12-22 | Nothing |
| `0.1.0-preview.4` | 2026-12-22 | One new type, `ISemdisStoreDecorator`. Nothing that existed changed |
| `0.1.0-preview.5` | 2027-01-01 | **`GetStorageKey` of the built-in normalizer gives another key for text on several lines** (`fd5210e`, [ADR 0019](0019-multi-line-text-keeps-its-layout.md)), so the keys a provider stored for such text no longer match. `SemdisStoreBase` came with three helper types on 2026-12-24 (`690fc85`), and a day later `StoreRecord`, `StoreCapabilities` and `StoreSettings` each got a member for sources (`8be9f74`). `ISemdisStore` got `RemoveTenantAsync` (`b4d9a5c`) and `FindCandidatesAsync` (`07ff027`), which a store that does not have them still compiles without. The conformance kit grew from 53 to 84 tests, and one of the old tests became stricter (`823aa0b`), so a store that passed before can fail |

`preview.3` and `preview.4` broke nothing in the seam, but both came out on one day, so they prove little. The largest part of it, `SemdisStoreBase`, first ships in `preview.5`. Every provider we know of was written in this repository, by the people who can change the seam when it does not fit.

One change is still planned that a provider will see: step 5 of the engine plan moves the in-memory bookkeeping (`IsReferenced`, `EstimatedBytes` and others) out of `CacheEntry`, the type every store returns ([ADR 0007](0007-core-engine-frozen-until-redesign.md)).

## Decision

**Not yet.** The marker stays until the first 1.0 release candidate. It comes off there when all of this is true:

1. **The smaller contracts of engine step 5 have landed.**
2. **The last two previews before the candidate brought no breaking change to the seam.** Step 5 is such a change, so the count starts after it.
3. **A provider that lives outside this repository passes the conformance kit**, or the owner decides to go without one.

If one of them is not true, the marker stays.

**Where it comes off:** `ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `StoreCapabilities`, `StoreCreationContext`, `StoreSettings`, `IQuestionNormalizer` and `SemdisStoreBase`. The types these cannot be used without go with them: `StoreRecord`, `StoreScopeState` and `StoreWriteOutcome`.

**What we promise then:** the normal rules of [STABILITY.md](../../STABILITY.md), with no exception for the seam. A breaking change is announced, a member is marked `[Obsolete]` first where possible, and from 1.0 on a break needs a new major version. A new abstract member on `SemdisStoreBase` breaks every provider, so new members must be virtual with a default that is safe.

**What stays experimental on purpose:** the plug-ins of the in-memory engine, `IVectorIndex`, `IVectorIndexFactory`, `IEvictionPolicy`, `EvictionPolicyBase`, `ISizeEstimator` and `IMatchGuard`. Steps 2 to 4 of the engine plan can change them, and 1.0 does not wait for those steps. For these types this replaces the "until 1.0" of [ADR 0003](0003-public-types-behind-interfaces-with-base-classes.md).

**Not decided:** the marker on `ISemdisStoreDecorator`, `IQuestionNormalizerFactory`, `QuestionNormalizerBase`, `IEmbedderDecorator` and `CallDeadline`, and on the public types of the six stores built on `SemdisStoreBase`.

## Consequences

- Nothing changes in the code today. A provider keeps `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` in its project.
- 1.0 does not wait for step 5. If it comes first, the seam is still experimental in 1.0.
- The third condition needs somebody else. If you write a provider, open an issue and tell us what did not fit.

## Related

- [STABILITY.md](../../STABILITY.md)
- [Storage providers](../extending/storage-providers.md)
- [ADR 0011: store factory and capability flags](0011-store-factory-and-capabilities.md)
- [ADR 0021: a store base class](0021-store-base-and-scope-ledger.md)
- [Decisions index](README.md)
