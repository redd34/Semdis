# ADR 0011: Store factory and capability flags

**What this is:** the decision to choose a cache's store through an `ISemdisStoreFactory` that reports what the store can do, to fail at startup when a setting needs something the store cannot do, and to ship a shared test kit (`Semdis.Testing`) that any provider runs. Read it before you build a storage provider or change how a cache gets its store.

- **Status:** Accepted. Built on the `a-stores` track after pull request #6. Superseded in part by [ADR 0014](0014-async-store-contract.md): the synchronous `ISemdisStore` members it names are now asynchronous.

## Context

Before this change `CacheComposer` created `InMemoryStore` directly, so no other store could be used. The owner wants Semdis to work with many databases and algorithms. A provider needs more than a bare store to be built: the cache name, the cache settings, the embedding model id and vector length (to size a vector column), the container and the clock. Providers also differ in what they can do: a store may have no tags, no expiry or no size limits, and a user could set those and get a cache that quietly ignores them. The core engine in `src/Semdis.InMemory` is frozen ([ADR 0007](0007-core-engine-frozen-until-redesign.md)), so `InMemoryStore` cannot grow capability members.

## Decision

- **A factory, not a bare store.** `ISemdisStoreFactory` (`Semdis.Abstractions`) has `Capabilities` and `Create(StoreCreationContext)`. The context carries `CacheName`, `StoreSettings`, `EmbedderIdentity`, `Services` and `TimeProvider`. `StoreSettings` lives in Abstractions so a provider references that one package. `SemdisStoreFactoryBase` is the template class. All of it is `[Experimental("SEMDIS001")]` like the other plug-in contracts.
- **Capabilities are reported by the factory**, not by the store, because the engine is frozen. `StoreCapabilities` is a `[Flags]` enum. `Baseline` (`SemanticSearch | ExactMatch | ScopeVersions`) is mandatory: the facade always does both lookups and always passes a scope version token when it stores, so a store without them cannot work. The optional flags are `Tags`, `TimeToLive`, `SizeLimits` and `ComponentOverrides`.
- **In-memory is the default.** `InMemoryStoreFactory` lives in the `Semdis` package, not in `Semdis.InMemory`, for the same reason. It holds the code that used to be in `CacheComposer`, moved unchanged, so behaviour with nothing configured is identical. It reports every capability. It is registered with `TryAdd`, so replacing it is one `AddSingleton<ISemdisStoreFactory, ...>()` before `AddSemdis`.
- **Choice per cache.** `ISemdisCacheBuilder` gets `UseStore(instance)`, `UseStore(factory)`, `UseStore<TFactory>()` and `UseInMemory()`. The choice is stored in `IComponentRegistry.StoreFactory`, so two named caches can use different stores, and `SemdisCache.Create` (no DI) works with the same builder. `UseInMemory()` takes no configure action: in-memory tuning already has the five `Use*` methods, and a second options object would be a second way to do the same thing.
- **In-memory component overrides** (`UseNormalizer`, `UseVectorIndex`, `UseEvictionPolicy`, `UseSizeEstimator`, `UseMatchGuard`) reach only the in-memory factory, through `ComposedStoreCreationContext`, a record derived from `StoreCreationContext` that only the composer creates. The provider-neutral contract stays small.
- **Fail at startup.** `IStoreCapabilityValidator` (default `StoreCapabilityValidator`) runs inside `CacheComposer` after the store factory is chosen. It checks the baseline, the default `TimeToLive`, the three limits and the component overrides, collects every problem, and throws one `InvalidOperationException`, for example: `Cache 'orders': TimeToLive is set to 00:05:00 but store 'PgVectorStoreFactory' does not support StoreCapabilities.TimeToLive. Remove the setting or use a store that supports it.` `SemdisStartupValidator` already turns composer errors into "Semdis cache 'x' failed to start: ..." at host start.
- **What cannot be checked at startup.** Tags and a time to live set on a single entry arrive with each call. The contract: a store that lacks `Tags` or `TimeToLive` throws `NotSupportedException` from `Store`/`TryStore` (or `RemoveByTag`) instead of ignoring the value. A new `StoreStatus` was not added for this, because that would change a shipped enum.
- **A shared test kit.** `Semdis.Testing` is a fifth shipped package that references only `Semdis.Abstractions` (plus xUnit's assert and extensibility packages and `FakeTimeProvider`). `SemdisStoreConformanceTests` is an abstract xUnit class: a provider overrides `CreateFactory()` and gets 47 tests. Tests for optional capabilities are skipped when the factory does not report them; baseline tests never are. The kit is proven by `tests/Semdis.Testing.Tests`: it passes against `InMemoryStoreFactory`, and fails, on the expected tests only, against deliberately broken stores that ignore scopes, expiry, tags or version tokens, or that accept tags they cannot keep.

## Consequences

- A provider is a store, a factory and a kit class. It plugs in with one line, and the cache facade, the chat middleware and the embedders do not change.
- `Baseline` forbids a store that cannot do version tokens. This is deliberate (late-write protection is a core promise, see [ADR 0004](0004-observe-mode-default-calls-provider-once.md) and [ADR 0005](0005-cache-scope-partitions-and-sha256-fingerprint.md)), but a provider author may find it strict. A provider on a store without atomic compare-and-set needs a second system for the counter.
- Members were added to `ISemdisCacheBuilder`, `IComponentRegistry` and the `CacheComposer` constructor. Anyone who implements those interfaces outside this repo must add the members. The package is pre-release, and the new API sits in `PublicAPI.Unshipped.txt`.
- Callers of `UseStore` see the experimental diagnostic `SEMDIS001`, as for `UseVectorIndex`.
- The `Semdis.Testing` package brings `Microsoft.Extensions.TimeProvider.Testing`, `xunit.v3.assert` and `xunit.v3.extensibility.core` to a provider's test project, so that project must use xUnit v3.
- Not decided or not built: a real database provider, an async store contract, choosing the store from configuration (the type cannot safely be named from a config file yet), a distributed scope version, and the redesign of the engine, which may change `ISemdisStore` and so the kit.
- `StoreResult` and `CacheEntryTooLargeException` still cannot be built outside Abstractions, so a provider must solve that first. See [storage providers](../extending/storage-providers.md#gaps-in-the-repo-today).

## Related

- [Storage providers](../extending/storage-providers.md)
- [Hosting and DI](../components/hosting-and-di/README.md)
- [Abstractions](../components/abstractions/README.md)
- [Testing](../engineering/testing.md)
- [ADR 0003](0003-public-types-behind-interfaces-with-base-classes.md), [ADR 0007](0007-core-engine-frozen-until-redesign.md)
- [Decisions index](README.md)
