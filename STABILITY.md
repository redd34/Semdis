# Stability

The first published version was `0.1.0-preview.1`. Every version after it, and `main`, is a **breaking change for anyone who implements `ISemdisStore` or `ISemdisScopedCache`**: the store contract is asynchronous ([ADR 0014](docs/decisions/0014-async-store-contract.md)). Code that only calls the cache through `ISemdisCache` and `SemdisCache` is not affected. This page says what you can rely on and how changes are announced.

## While the version starts with 0

- **Any public API may change in a minor version** (0.1 to 0.2). We keep changes small and try to avoid churn, but we do not promise source or binary compatibility yet.
- Preview versions (`-preview.N`) can change from one preview to the next.
- Package versions move together: every Semdis package (today `Semdis.Abstractions`, `Semdis.InMemory`, `Semdis`, `Semdis.Extensions.AI`, `Semdis.Storage.PostgreSql`, `Semdis.Storage.CosmosDb`, `Semdis.Storage.DynamoDb`, `Semdis.Storage.Qdrant`, `Semdis.Storage.Redis`, `Semdis.Storage.MongoDb`, `Semdis.Storage.Sqlite`, `Semdis.Dashboard` and `Semdis.Testing`) shares one version. Use the same version for all of them.

## What we keep unless we say otherwise

These are the promises the design is built on. If one must change, it is announced as a breaking change.

- **The scope model.** Entries are partitioned by tenant, authorization scope, knowledge revision, request context and embedding model. A lookup never crosses scopes.
- **The lookup guarantees.** Exact match first, then semantic match above the threshold; expired entries are never returned.
- **Observe is the default chat mode.** In Observe the provider is called exactly once, and its answer is never replaced. Serving cached answers happens only when you switch a cache to Serve mode, and whenever Serve calls the provider, it calls it exactly once.
- **The cache never makes a request fail** in the chat middleware, nor in `GetOrCreateAsync` unless you set `ThrowOnCacheFailure`. Wrong input still throws.

## Experimental APIs

Some types are marked `[Experimental("SEMDIS001")]`. They are the extension points for the engine: `IVectorIndex`, `IVectorIndexFactory`, `IQuestionNormalizer` (and `QuestionNormalizerBase`), `IQuestionNormalizerFactory` (both now in `Semdis.Abstractions`), `IEvictionPolicy` (and `EvictionPolicyBase`), `ISizeEstimator` and `IMatchGuard`, and the store plug-in seam: `ISemdisStoreFactory` (and `SemdisStoreFactoryBase`), `StoreCapabilities`, `StoreCreationContext`, `StoreSettings` and `ISemdisStoreDecorator`. So are `SemdisStoreBase` with `StoreRecord`, `StoreScopeState` and `StoreWriteOutcome`, and every public type of the Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite stores. An abstract member added to `SemdisStoreBase` later breaks every provider built on it, and a change to what a database holds may need a new cache.

- They may **change or be removed in any release**, including a preview or patch.
- Using the built-in components needs nothing. Implementing your own interface reports warning `SEMDIS001`. To opt in, add `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` to your project.
- The engine behind them is changing in small steps ([ADR 0007](docs/decisions/0007-core-engine-frozen-until-redesign.md)), so expect these to move first.

**When the marker comes off.** The types a store provider is built on (`ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `StoreCapabilities`, `StoreCreationContext`, `StoreSettings`, `IQuestionNormalizer`, and `SemdisStoreBase` with its three helper types) lose it in the first 1.0 release candidate, if by then:

1. the in-memory bookkeeping is out of `CacheEntry`, which changes what a provider sees;
2. the last two previews brought no breaking change to these types;
3. a provider that lives outside this repository passes the conformance kit, or the owner decides to go without one.

From then on the normal rules of this page hold for them, like for any other public type. The plug-ins of the in-memory engine (`IVectorIndex`, `IVectorIndexFactory`, `IEvictionPolicy`, `EvictionPolicyBase`, `ISizeEstimator` and `IMatchGuard`) stay experimental on purpose, also after 1.0. The reasons are in [ADR 0028](docs/decisions/0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md).

## How breaking changes are announced

- In [CHANGELOG.md](CHANGELOG.md) under a **Changed** or **Removed** heading.
- In the GitHub release notes.
- In the public API files. Before 1.0 the `PublicAPI.Shipped.txt` files stay empty and every public member is listed in `PublicAPI.Unshipped.txt`, so a breaking change shows up in the diff of the `PublicAPI.Unshipped.txt` files. From 1.0 on, the entries move to `PublicAPI.Shipped.txt` and changes to shipped members show up there.

## Deprecation

Where possible, a member is first marked `[Obsolete]` for at least one preview before it is removed. Experimental APIs may skip this.

## What 1.0 will mean

We plan to call it 1.0 when: at least one database store ships beside the in-memory one (done), the experimental markers can be removed or kept on purpose ([when](#experimental-apis)), and the public API has been used for real for a while. 1.0 does not wait for all the planned steps of the in-memory engine: that work sits behind `ISemdisStore` and the experimental interfaces, so it can land in a later version. From 1.0 on, we follow semantic versioning: breaking changes only in a new major version.
