# Hosting and DI

**What this is:** how the `Semdis` package plugs into a .NET application: `AddSemdis`, named caches, the two builders, how options are layered, how a cache is composed from its parts, how the embedder is chosen, which services you can replace, and what is checked at startup. Read it when you wire Semdis into `Program.cs`, when you want to swap a part (embedder, eviction policy, and so on), or before you add a new storage provider.

All code is in `src/Semdis/`. The folders follow the namespaces: `DependencyInjection/`, `Composition/`, `Stores/`, `Embeddings/`, `Telemetry/`, `Sweeping/`, `Resilience/`, `Concurrency/`, `Calibration/`, `Interfaces/` and `Constants/`. (The separate `Semdis.Testing` kit has its own namespaces `Semdis.Testing.Conformance`, `Semdis.Testing.Constants` and `Semdis.Testing.Interfaces`.) The exceptions are `SemdisServiceCollectionExtensions.cs` (`AddSemdis`), `SemdisMetricsBuilderExtensions.cs` (`AddMetrics`), `SemdisSweeperBuilderExtensions.cs` (`AddSweeper`) and `SemdisCircuitBreakerBuilderExtensions.cs` (`AddCircuitBreaker`) in `src/Semdis/DependencyInjection/`, which use the namespace `Microsoft.Extensions.DependencyInjection` so that they show up in IntelliSense next to every other `AddX` method (a documented, suppressed IDE0130 warning).

## Quick start

```csharp
services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(myGenerator);

services.AddSemdis(builder.Configuration.GetSection("Semdis"))   // the section is optional
    .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(6))
    .AddCache("faq",  c => c.Configure(o => o.SimilarityThreshold = 0.9f))
    .AddCache("docs", c => c.Configure(o => o.SimilarityThreshold = 0.8f));

ISemdisCache faq = serviceProvider.GetRequiredKeyedService<ISemdisCache>("faq");
```

This is the shape used by `samples/Semdis.Sample/Program.cs`. The pieces are explained below.

## AddSemdis

`AddSemdis` has two overloads (`src/Semdis/DependencyInjection/SemdisServiceCollectionExtensions.cs`):

- `AddSemdis(this IServiceCollection services)`
- `AddSemdis(this IServiceCollection services, IConfiguration? configuration)`

The `IConfiguration` you pass is the **Semdis section itself**, for example `GetSection("Semdis")`. The code never hard-codes the name `"Semdis"`. It only reads the children `Defaults` and `Caches` of whatever section you give it (constants in `src/Semdis/Constants/SemdisConstants.cs`).

It returns an `ISemdisBuilder`. It is safe to call more than once: later calls reuse the first call's state, so every cache ends up visible to the same provider. If you pass two **different** non-null configuration sections, it throws `InvalidOperationException` ("AddSemdis was called more than once with different configuration sections...").

### What it registers

| Service | Lifetime | How it is registered | Source |
|---|---|---|---|
| `ISemdisRegistrations` (default `SemdisRegistrations`) | singleton instance | added at call time, or an instance you registered earlier is adopted | `DependencyInjection/SemdisRegistrations.cs` |
| `IConfigureOptions<SemdisCacheOptions>` | singleton | `Add` (not replaceable); forwards to `ISemdisRegistrations` | `SemdisServiceCollectionExtensions.cs` |
| `IValidateOptions<SemdisCacheOptions>` (`SemdisCacheOptionsValidator`) | singleton | `TryAddEnumerable`, so extra validators can be added | `SemdisCacheOptionsValidator.cs` |
| `IValidateOptions<SemdisStartupCheck>` (`SemdisStartupValidator`) plus `ValidateOnStart` | singleton | `Add` (not replaceable) | `DependencyInjection/SemdisStartupValidator.cs` |
| `IQuestionNormalizerFactory` (`QuestionNormalizerFactory`) | singleton | `TryAdd` | `src/Semdis.Abstractions/Matching/QuestionNormalizerFactory.cs` |
| `IEmbedderResolver` (`EmbedderResolver`) | singleton | `TryAdd` | `Embeddings/EmbedderResolver.cs` |
| `ISemdisStoreFactory` (`InMemoryStoreFactory`) | singleton | `TryAdd`: the default store of every cache that does not choose one | `Stores/InMemoryStoreFactory.cs` |
| `IStoreCapabilityValidator` (`StoreCapabilityValidator`) | singleton | `TryAdd` | `Stores/StoreCapabilityValidator.cs` |
| `ICacheComposer` (`CacheComposer`) | singleton | `TryAdd` | `Composition/CacheComposer.cs` |
| `ISemdisCacheFactory` (`SemdisCacheFactory`) | singleton | `TryAdd` | `DependencyInjection/SemdisCacheFactory.cs` |
| `ISemdisCacheProvider` (`SemdisCacheProvider`) | singleton | `TryAdd` | `DependencyInjection/SemdisCacheProvider.cs` |
| unkeyed `ISemdisCache` | singleton | `TryAdd`, via `ISemdisCacheFactory.ResolveUnkeyed` | `SemdisServiceCollectionExtensions.cs` |

Why `TryAdd`? It keeps the **first** registration. So if you register your own implementation before calling `AddSemdis`, yours wins. That is the whole replacement mechanism (see [Replaceable services](#replaceable-services)).

## Builders

Two builder interfaces, both in `src/Semdis/Interfaces/`, with public non-sealed default implementations in `src/Semdis/DependencyInjection/`.

### ISemdisBuilder (`SemdisBuilder`)

| Member | What it does |
|---|---|
| `Services` | The `IServiceCollection`. |
| `ConfigureDefaults(Action<SemdisCacheOptions>)` | Adds an action applied to **every** cache's options, whether called before or after `AddCache`. |
| `AddCache(string name, Action<ISemdisCacheBuilder>? configure = null)` | Registers a named cache. A null or empty name throws `ArgumentException`. A duplicate name throws `InvalidOperationException`. |

The extension method `AddMetrics()` turns on [cache metrics](../telemetry/README.md#cache-metrics) for every cache of the container, `AddSweeper()` turns on the [removal of expired entries on a timer](#removing-expired-entries-on-a-timer), and `AddCircuitBreaker()` turns on the [circuit breakers](#circuit-breakers).

For each `AddCache` the builder also registers `AddOptions<SemdisCacheOptions>(name)` with `ValidateDataAnnotations()` and `ValidateOnStart()`, and a **keyed singleton** `ISemdisCache` under the cache name.

### ISemdisCacheBuilder (`SemdisCacheBuilder`)

This is what you receive inside `AddCache("name", c => ...)`.

| Member | What it does |
|---|---|
| `Name`, `Services` | The cache name and the service collection. |
| `Configure(Action<SemdisCacheOptions>)` | Options code for this cache only. |
| `UseEmbeddingGenerator(instance)` / `UseEmbeddingGenerator(factory)` | Use a specific `IEmbeddingGenerator<string, Embedding<float>>`. |
| `UseEmbeddingGeneratorKey(object serviceKey)` | Look the generator up as a keyed DI service. |
| `UseEmbedder(Func<ComponentContext, IEmbedder>)` | Replace the whole embedder (skips the generator logic). |
| `UseNormalizer(...)` | `IQuestionNormalizer` for exact matching. |
| `UseVectorIndex(...)` | `IVectorIndexFactory`. |
| `UseTwoStepIndex(Action<TwoStepIndexOptions>? configure = null)` | Extension method: the shipped [two-step index](../../extending/indexes-and-algorithms.md#the-two-step-index), faster lookups with the same answers. Sets `UseVectorIndex`, so the last call wins. [Settings](../configuration/README.md#twostepindexoptions). |
| `UseHnswIndex(Action<HnswIndexOptions>? configure = null)` | Extension method: the shipped approximate [HNSW index](../../extending/indexes-and-algorithms.md#the-hnsw-index) for very large scopes. Sets `UseVectorIndex` too. [Settings](../configuration/README.md#hnswindexoptions). |
| `UseEvictionPolicy(...)` | `IEvictionPolicy` (the sample uses `ClockEvictionPolicy`). |
| `UseSizeEstimator(...)` | `ISizeEstimator`. |
| `UseMatchGuard(...)` | `IMatchGuard`. |
| `UseStore(ISemdisStoreFactory)` / `UseStore(Func<ComponentContext, ISemdisStoreFactory>)` | Use a specific store factory for this cache. |
| `UseStore<TFactory>()` | Register `TFactory` as a singleton (`TryAdd`) and resolve it from the container. Without DI it needs a public parameterless constructor, otherwise a plain `InvalidOperationException` names the cache and the type. |
| `UseInMemory()` | Use the in-memory store for this cache, even if the container's default store factory was replaced. |
| `ConfigureComponent<TOptions>(string sectionName, Action<TOptions>? configure = null)` | Declares typed options for a custom component, bound from `Caches:{name}:Components:{sectionName}`. |

Each `Use*` call stores a factory in the cache's `IComponentRegistry` (`src/Semdis/Interfaces/IComponentRegistry.cs`, default `Composition/ComponentRegistry.cs`). If you call the same `Use*` twice, the **last call wins**. A part you do not set is left unset. The normalizer then comes from `IQuestionNormalizerFactory.Create(ExactMatch)` (`src/Semdis/Stores/InMemoryStoreFactory.cs`); the other four stay `null` and the in-memory engine uses its own default. `UseStore` works the same way, through `IComponentRegistry.StoreFactory`, so each named cache can use a different store (see [storage providers](../../extending/storage-providers.md)).

> Semdis never disposes an embedding generator, whether you pass an instance or a factory result. Register the generator in DI (keyed if you like) and let the container own its lifetime.

## Named caches and keyed services

Every cache has a name. You get a cache in one of three ways:

1. **Keyed service** (the main way): `sp.GetRequiredKeyedService<ISemdisCache>("faq")` or `[FromKeyedServices("faq")]` on a constructor parameter.
2. **Provider**: inject `ISemdisCacheProvider` (defined in `Semdis.Abstractions`; default `SemdisCacheProvider`). It has `Names`, `GetCache(name)` (throws `KeyNotFoundException` listing the registered names) and `TryGetCache`.
3. **Unkeyed** `ISemdisCache`: resolved by `SemdisCacheFactory.ResolveUnkeyed`. If exactly one cache is registered, you get it. Otherwise you get the cache named `default` if it exists. If neither is true it throws `InvalidOperationException` and tells you to use a keyed service or the provider.

Caches are singletons. A cache is **composed once, the first time it is resolved** (or at startup validation, see below).

A cache that exists only in `appsettings.json` is **not** created. Config only supplies values. Each cache must be declared in code with `AddCache`.

## Options layering

Options for one cache are built in four layers. Later layers win.

![Four layers of options, applied in order: Defaults section, Caches section for the name, ConfigureDefaults code, then the cache's own Configure code](../../assets/images/components/hosting-options-layering.svg)

1. `{section}:Defaults` from configuration.
2. `{section}:Caches:{name}` from configuration.
3. Every `ConfigureDefaults(...)` action, in call order.
4. The cache's own `Configure(...)` actions, in call order.

The code is `SemdisRegistrations.Configure(string? name, SemdisCacheOptions options)` in `src/Semdis/DependencyInjection/SemdisRegistrations.cs`. Points worth knowing:

- Configuration is optional. Without it, layers 1 and 2 are skipped.
- Layers 3 and 4 beat configuration. So a value set in code overrides `appsettings.json`.
- Binding uses `IConfiguration.Bind`, which uses reflection. That is why the `Semdis` package is not marked AOT compatible (`IsAotCompatible=false` in `src/Semdis/Semdis.csproj`).
- Component options (from `ConfigureComponent`) are bound separately from `Caches:{name}:Components:{sectionName}`. `UseTwoStepIndex()` reads `TwoStepIndex` this way, and `UseHnswIndex()` reads `HnswIndex`.
- The chat middleware has its own options with the same layering idea. See [configuration](../configuration/README.md) and [chat-middleware](../chat-middleware/README.md).

The full list of options and defaults is on the [configuration](../configuration/README.md) page.

## Composition

"Composition" means turning options plus chosen parts into a working `SemdisCache`. It happens in `CacheComposer.Compose` (`src/Semdis/Composition/CacheComposer.cs`).

![Resolving a keyed ISemdisCache goes through SemdisCacheFactory to CacheComposer, which resolves the embedder and returns a SemdisCache](../../assets/images/components/hosting-composition.svg)

1. Your code resolves the keyed `ISemdisCache`.
2. `SemdisCacheFactory.Create` reads `IOptionsMonitor<SemdisCacheOptions>.Get(name)` and builds a `CacheBuildContext` (name, options, registry, services, `TimeProvider`).
3. `CacheComposer.Compose(context)` runs.
4. It asks `IEmbedderResolver` for the `IEmbedder`, and passes it through every registered `IEmbedderDecorator` in turn. With none registered, the embedder stays as it was resolved.
5. It requires `SimilarityThreshold` and builds a `StoreSettings` record (threshold, exact-match mode, time to live and the limits).
6. **Store choice.** It uses the factory from `UseStore`/`UseInMemory` (`IComponentRegistry.StoreFactory`) or, if the cache did not choose one, the container's default `ISemdisStoreFactory`. That default is `InMemoryStoreFactory` unless you replaced it. An application with only database stores can [leave the engine out](#leave-out-the-in-memory-engine).
7. **Capability check.** `IStoreCapabilityValidator` compares what the cache settings need with `ISemdisStoreFactory.Capabilities` and throws one plain `InvalidOperationException` that names the cache, each setting and each missing capability. Startup validation (below) reports it as "Semdis cache 'x' failed to start: ...".
8. **Create the store.** `factory.Create(new ComposedStoreCreationContext(...))` builds the store. For `InMemoryStoreFactory` this is the same code that used to live in the composer: it builds `InMemoryStoreOptions` from the settings and the optional components (normalizer, vector index, eviction policy, size estimator, match guard). The normalizer defaults to `IQuestionNormalizerFactory.Create(options.ExactMatch)`, a registered and replaceable service, so the `ExactMatch` option decides which normalizer you get. The other four are passed as `null` and the engine picks its own default.
9. **Wrap the store.** Every registered `ISemdisStoreDecorator` gets the store in turn (see [store decorators](#store-decorators)). With none registered, the store stays as its factory made it.
10. It returns `new SemdisCache(name, store, embedder)`. With `ShareConcurrentMisses` on, it also gives the cache a table of running misses, with the normalizer that the store uses: made the same way as in step 8 for a store with `ComponentOverrides`, and the default one for any other store.

The two context records, both `sealed record`, are the parts you see in your factory lambdas:

| Type | Members you use | Source |
|---|---|---|
| `CacheBuildContext` | `Name`, `Options`, `Registry`, `Services` (null outside DI), `TimeProvider` | `Composition/CacheBuildContext.cs` |
| `ComponentContext` | `CacheName`, `Services`, `TimeProvider`, `Options`, `GetComponentOptions<TOptions>()` | `Composition/ComponentContext.cs` |

`GetComponentOptions<TOptions>()` only works while the cache is being composed. Calling it later throws `InvalidOperationException`.

`CacheComposer`'s constructor takes six optional parameters (normalizer factory, embedder resolver, default store factory, capability validator, store decorators, embedder decorators). With none given it builds the in-memory store, so the non-DI path behaves as before. `ICacheComposer.Compose` still returns the concrete `SemdisCache`.

> **Not built yet (PLANNED):** choosing the store from `appsettings.json`. Only code registration (`UseStore`) exists, because a store type cannot safely be named from configuration yet. See the [storage providers guide](../../extending/storage-providers.md).

### Store decorators

An `ISemdisStoreDecorator` (`Semdis.Abstractions`, experimental) wraps the store of **every** cache in the container, whatever store each one uses. `AddMetrics()` and `AddCircuitBreaker()` are built on it. Use it for anything that should sit between a cache and its store, such as logging or fault injection in tests.

```csharp
public class SlowCallLogging(ILogger<SlowCallLogging> logger) : ISemdisStoreDecorator
{
    public ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store) =>
        new SlowCallLoggingStore(store, context.CacheName, logger);   // your ISemdisStore that passes every call on
}

services.AddSingleton<ISemdisStoreDecorator, SlowCallLogging>();   // before or after AddSemdis
```

- Writing one reports `SEMDIS001` until you [opt in](../abstractions/README.md#experimental-semdis001).
- **Order:** decorators apply in registration order, so the last one registered is the outermost. With `AddMetrics()` first and `SlowCallLogging` second, a call goes through the logging, then the metrics, then the real store.
- `context` is what the store was created from, and `capabilities` is what its factory reports.
- Pass on every member of `ISemdisStore`, also `RemoveTenantAsync`. It has a default implementation, so the compiler does not remind you: without it, the call throws `NotSupportedException` with the name of your decorator.
- To leave a cache alone, return the `store` you were given. Returning `null` throws an `InvalidOperationException` that names the cache and the decorator.
- `SemdisCache.Store` returns the outermost wrapper.
- `IEmbedderDecorator` (`Semdis.Interfaces`, experimental) does the same for the embedder of every cache. The embedder it returns must keep the same `Identity`.
- Decorators work only through the container. `SemdisCache.Create` ignores them, and an `ICacheComposer` of your own must apply them itself.

Why it exists and why it has no base class: [ADR 0016](../../decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md).

### Removing expired entries on a timer

An expired entry is never returned, but it takes up memory or disk until something removes it: a later write or eviction in the in-memory store, and only `CompactAsync` in the database stores. `AddSweeper()` calls `CompactAsync` on a timer, for every cache of the container and any store.

```csharp
builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq")
    .AddSweeper(o => o.Interval = TimeSpan.FromMinutes(10));   // before or after AddCache; the default is 5 minutes

// Optional: log the sweeps that fail.
builder.Services.AddOptions<SemdisSweeperOptions>().Configure<ILogger<Program>>((o, logger) =>
    o.OnError = (cache, error) => logger.LogWarning(error, "Removing expired entries of cache {Cache} failed.", cache));
```

- **It is off by default.** Without the call there is no timer.
- **Start:** a cache's timer starts when the cache is created. In a .NET host that is at startup, through the [startup check](#startup-validation). Without a host it is the first time you resolve the cache.
- **Stop:** disposing the container cancels a running sweep and waits for it to end. A host does this on shutdown, after its hosted services have stopped. The wait has no time limit of its own, so a store of your own must obey the cancellation token, as the [conformance kit](../../engineering/testing.md#the-store-conformance-kit) checks. `ServiceProvider.Dispose()` cancels without waiting; prefer `DisposeAsync()`.
- **Caches do not affect each other.** Each has its own timer. A slow sweep delays only the next sweep of the same cache.
- **A failed sweep** calls `OnError`, and the cache is tried again after the next interval. It never stops the application. Without `OnError`, and without `AddMetrics()` (which counts it as an error), you will not see it.
- **Several processes on one PostgreSQL database** may all sweep. They skip rows that another one holds.
- **On the other database stores a sweep goes through every entry of the cache,** and reads the state of each scope with live entries. DynamoDB scans the whole table and Cosmos DB queries every partition, and both charge for it. Every process sweeps on its own, so the cost grows with the number of processes. Set a longer `Interval` there, or call `CompactAsync` from one scheduled job instead. See the cost notes in [storage providers](../../extending/storage-providers.md).
- `SemdisCache.Create` has no container, so call `CompactAsync` yourself there.

The timer uses the registered `TimeProvider`, so a test can advance it. To replace the sweeper, register your own transient `IExpirySweeper` before you call `AddSweeper()`. The settings are in the [configuration reference](../configuration/README.md#semdissweeperoptions), and [ADR 0022](../../decisions/0022-the-sweeper-lives-as-long-as-the-container.md) says why it is not an `IHostedService`.

### When the cache fails

When the store or the embedder fails, `GetOrCreateAsync` treats it as a miss: it calls your factory and returns the answer, without storing it. Your request does not fail because of the cache.

```csharp
builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq")
    .AddCircuitBreaker();   // recommended: in an outage, calls stop waiting for the dependency

// Recommended: log the failures. The handler runs inside the request, so it must return quickly.
builder.Services.AddOptions<SemdisCacheOptions>("faq").Configure<ILogger<Program>>((o, logger) =>
    o.OnCacheFailure = (cache, error) => logger.LogWarning(error, "Cache {Cache} failed.", cache));
```

| What fails | What `GetOrCreateAsync` does |
|---|---|
| Reading the scope version, the exact lookup, the embedding or the semantic lookup | Calls the factory and returns its answer. Nothing is stored. |
| Storing the answer | Returns the answer, also with `ThrowOnCacheFailure`, because it is paid for. |
| The factory | Throws what the factory threw. |
| The caller has cancelled | Throws, and does not start the factory. A timeout inside the store or embedder is not this case: it is a failure like any other. |
| The question is wrong, such as only white space | Throws the `ArgumentException` of the store. |

- **You pay for every answer while the cache is down.** So watch the counter [`semdis.cache.fallbacks`](../telemetry/README.md#calls-that-went-on-without-the-cache), which works without `AddMetrics()`, or set `OnCacheFailure`. A mistake in the setup, such as a missing table or a vector of the wrong length, shows only there.
- **A call waits for at most one failing operation.** After a failure it does no more cache work.
- **While the store is down, [`ShareConcurrentMisses`](#sharing-concurrent-misses) does not limit the factory calls**, because calls are shared by scope version and that is unknown. With only the embedder down, callers still share.
- **`ThrowOnCacheFailure = true`** makes the failures in the first row throw instead. You can set it per cache, also in configuration.
- **The other calls still throw:** `GetAsync`, `SetAsync`, `GetScopeVersionAsync` and the removals.

The reasons are in [ADR 0034](../../decisions/0034-a-cache-failure-is-a-miss-in-getorcreateasync.md).

### Circuit breakers

When a database or an embedding service is down, each request still tries it and waits for a timeout. `AddCircuitBreaker()` stops that: after several failures in a row the dependency is not called for a while, and then tried again with one call.

```csharp
builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq")
    .AddCircuitBreaker(o =>                             // before or after AddCache
    {
        o.FailureThreshold = 5;                         // the default
        o.BreakDuration = TimeSpan.FromSeconds(30);     // the default
        o.MinCancelledCallDuration = TimeSpan.FromSeconds(1);   // the default; your own timeout if that is shorter
    });
```

| State | What happens to a call | What ends it |
|---|---|---|
| Closed | It is made as usual. | `FailureThreshold` failures in a row open the circuit. An answer starts the count again. |
| Open | It throws `CircuitOpenException` at once, without reaching the dependency. | `BreakDuration` passes. |
| Half-open | One call is made as a probe. The others still throw. | An answer closes the circuit. Otherwise the next probe comes one `BreakDuration` after this one. |

- **It is off by default**, and covers every cache of the container. Each cache has two circuits, one for its store and one for its embedder. With only the embedder down, exact hits go on.
- **For your code, an open circuit is one more failure of the dependency.** The [chat middleware](../chat-middleware/README.md#the-probe-and-deadlines) calls the model without the cache, and `GetOrCreateAsync` calls your factory ([when the cache fails](#when-the-cache-fails)). `GetAsync` and `SetAsync` throw where they threw before, with `CircuitOpenException` instead of the original error.
- **A cancelled call counts as a failure only if it was too slow.** The breaker sees a cancelled token, and that does not say whether a timeout or a user cancelled it.
  - **In the chat middleware** a call counts when the deadline of its stage has passed. A user who leaves does not count, and neither does a lookup that Observe mode stops because the model call has failed or was done first. In Observe mode the embedder has 5 seconds (`Timeouts.ObserveEmbedding`), so one that hangs while the model answers sooner counts only when the call ran for `MinCancelledCallDuration`: lower one of the two if your model is fast.
  - **When you call the cache yourself** a cancelled call counts if it had run for `MinCancelledCallDuration`, 1 second by default. **If your own timeout is shorter, set the option to that timeout**, or calls that hang never open the circuit. Zero counts every cancelled call.
  - Other cancelled calls count neither as a failure nor as an answer. An answer that comes after the deadline does not count as one either.
- **What does not count:** `ArgumentException`, `CacheEntryTooLargeException` and `CacheEntryRefusedException`. They say that the input was wrong, not that the dependency is down. A write that a limit or the source policy refuses also does not count as an answer, because the database was not asked.
- **Removals always reach the store**, and so do `CompactAsync` and `GetStatsAsync`. They neither count nor close the circuit. An invalidation is never refused because lookups failed.
- **Only failures in a row count.** A store that answers some calls and fails others stays in use.
- **With `AddMetrics()`,** the order decides what is counted. With `AddCircuitBreaker()` first, refused store calls count in `semdis.cache.errors` with `error.type=CircuitOpenException`. With `AddMetrics()` first, only calls that reach the store are counted.
- `SemdisCache.Create` has no container. Wrap the store and embedder yourself in `CircuitBreakerStore` and `CircuitBreakerEmbedder`, and pass them to the `SemdisCache` constructor.

The breaker uses the registered `TimeProvider`. The settings are in the [configuration reference](../configuration/README.md#semdiscircuitbreakeroptions), and the reasons are in [ADR 0023](../../decisions/0023-circuit-breakers-count-cancelled-calls.md).

### Sharing concurrent misses

When many users ask the same new question at the same moment, each `GetOrCreateAsync` call embeds it and calls your factory, and each answer replaces the last. With `ShareConcurrentMisses` on, the first call does that work and the others wait for its answer.

```csharp
builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq", c => c.Configure(o => o.ShareConcurrentMisses = true));    // ConfigureDefaults sets it for every cache
```

- **It is off by default.** It can also be set in configuration, and works with `SemdisCache.Create`.
- **What is shared:** calls with the same scope, the same question as the exact lookup compares it (the storage key of the normalizer that the store uses), and the same scope version. A call made after an invalidation has another version, so it does not get an answer that was started before.
- **The first caller decides.** Its factory, state, tags and time to live are used for everyone. Put everything that changes the answer in the scope, as you must for the cache anyway.
- **Everyone gets the response as your factory returned it,** with every source, passage and metadata field, also those that `Sources:Save` leaves out or a source policy refuses. Those settings decide what is saved, not what is returned. If callers in one scope may not see the same documents, put them in different scopes or leave this off.
- **Cancelling one caller does not cancel the others.** That caller gets its `OperationCanceledException` at once. The token of your factory is cancelled only when every caller has gone.
- **After a caller has cancelled, nobody new joins that call.** A timeout is a cancellation too, so the call may be hanging, and the next caller starts a new one. Those already waiting keep the old one until their own deadline. The price is at most one more factory call for each caller that cancels. A [circuit breaker](#circuit-breakers) counts a hanging embedder or store once for each shared call, when its last caller gives up, if the call was too slow.
- **So the factory can outlive the request that started it.** Do not use anything in it that ends with that request, such as a scoped `DbContext` or `HttpContext`. Create what it needs inside the factory.
- **A failure of the factory reaches every caller that waits, and is not remembered.** The next call tries again.
- **While the store is down, nothing is shared.** Every call runs its own factory. See [when the cache fails](#when-the-cache-fails).
- **A factory must not ask the same cache the same question in the same scope.** It would wait for itself.
- **It works within one cache instance.** Processes that share a database do not see each other's calls, so each of them can still call the model once for the same question. See [what that costs and what would change it](../../extending/storage-providers.md#several-processes-and-concurrent-misses).
- **The [chat middleware](../chat-middleware/README.md) does not use it.** Neither do `GetAsync` and `SetAsync`.
- **With `AddMetrics()`,** each caller still counts its own exact miss, but only the shared call makes a semantic lookup and a write.
- **The database stores always use the default normalizer,** so a replaced `IQuestionNormalizerFactory` does not change what is shared with them. If you pass your own `InMemoryStoreFactory` to `UseStore`, give it the same `IQuestionNormalizerFactory` that is registered; `UseInMemory()` does that for you.
- **A normalizer of your own must support `GetStorageKey`.** If it does not, creating the cache fails with `NotSupportedException`.

The code is `src/Semdis/Concurrency/SharedCalls.cs`, and the reasons are in [ADR 0024](../../decisions/0024-shared-misses-belong-to-all-their-callers.md).

### Loading known answers

`SetManyAsync` stores many answers at once, for example the questions of a help page before the first user asks them.

```csharp
CacheSeedResult result = await cache.ForScope(scope).SetManyAsync(
[
    new CacheSeed(["How do I return an item?", "return policy"], new CachedResponse("Use the returns portal."))
        { Options = new CacheEntryOptions { Tags = ["help-page"] } },
    new CacheSeed("Do you ship abroad?", new CachedResponse("Yes, to 30 countries.")),
]);
Console.WriteLine($"{result.Stored} stored, {result.Rejected.Count} refused");
```

- **Several phrasings for one answer** make one entry each, and each counts against the limits. More phrasings find more questions by meaning. A shared tag removes them together.
- **The questions are embedded in batches of 64**, with one call to the model for each batch. An embedder of your own does this only if it [overrides `EmbedManyAsync`](../../extending/embedders.md#the-contract). If your provider takes fewer texts or tokens in one call, the load fails: load through an embedder of your own that splits the batch.
- **Everything is checked first.** A question that is empty, a missing answer or a wrong tag throws before anything is embedded or stored.
- **A refused entry does not stop the load.** It is in `Rejected` with the status and reason of the store, for example `RejectedTooLarge`.
- **A failure of the store or the embedder is thrown**, and so is a cancellation. What was stored stays. Run the same load again: a question that is there already is replaced.
- **An invalidation during the load refuses the rest** (`RejectedStaleScope`), because the scope version is read once, before the first embedding.
- **`Stored` counts what the store accepted.** If you load more than `MaxEntries`, the first entries are evicted again.
- **It cannot load answers for the [chat middleware](../chat-middleware/README.md).** Those live in scopes that hold a fingerprint of the whole request.

### Leave out the in-memory engine

`Semdis` depends on `Semdis.InMemory`, because a cache with no chosen store uses the in-memory store. If every cache of your application is in a database, you can leave the engine out. Add one line to the project file of the application, with the version of `Semdis` that you use:

```xml
<PackageReference Include="Semdis.InMemory" Version="..." ExcludeAssets="all" PrivateAssets="all" />
```

This is a standard NuGet setting, and nothing else changes. `Semdis.InMemory.dll` is no longer in the output. `System.Numerics.Tensors.dll` stays, because `Semdis.Abstractions` uses it.

- **Choose a store for every cache,** with `UseStore` or with an `ISemdisStoreFactory` registered before `AddSemdis`. A cache that still needs the in-memory store fails with an `InvalidOperationException` that names the cache and says what to do. The [startup check](#startup-validation) reports it when the host starts.
- **`UseTwoStepIndex()` and `UseHnswIndex()` do not compile,** because their options are types of the engine. They work only with the in-memory store anyway.
- **The line belongs in the application.** In a library it has no effect on the applications that use the library.

`tests/Semdis.NoInMemory.Tests` runs without the assembly, so a change that makes a database-only application need it fails there. The reasons are in [ADR 0029](../../decisions/0029-the-in-memory-engine-is-the-default-and-can-be-left-out.md).

### Without dependency injection

`SemdisCache.Create` (`src/Semdis/SemdisCache.Create.cs`) builds a cache with no container:

- `SemdisCache.Create(IEmbeddingGenerator<string, Embedding<float>> generator, float threshold)` builds a cache named `default`.
- `SemdisCache.Create(string name, Action<ISemdisCacheBuilder> configure)` gives you the builder.

This path applies only the cache's own `Configure` actions. It reads **no** configuration file and ignores `ConfigureDefaults`. It validates with `SemdisCacheOptionsValidator` (not DataAnnotations) and throws `OptionsValidationException` on failure. A generator **factory** that needs an `IServiceProvider` throws here, because there is none.

## Embedders

An `IEmbedder` (`src/Semdis.Abstractions/Interfaces/IEmbedder.cs`) turns text into a vector and reports an `EmbedderIdentity` (model id and dimensions, `src/Semdis.Abstractions/Embeddings/EmbedderIdentity.cs`). The identity matters: it becomes part of every scope, so a different model or dimension count lands in a different, empty partition. You cannot accidentally mix vectors from two models.

`MeaiEmbedder` (`src/Semdis/Embeddings/MeaiEmbedder.cs`) is the default adapter. It is the only `IEmbedder` adapter that calls an MEAI generator (other classes in the package, such as `EmbedderResolver` and the builder, also use `IEmbeddingGenerator` and `EmbeddingGeneratorMetadata`). It calls `generator.GenerateVectorAsync` and throws if the vector length differs from the configured dimensions.

`EmbedderResolver.Resolve` picks the embedder. **First match wins:**

1. `UseEmbedder(...)`. Used as is. Its identity is whatever it reports.
2. A generator, found in this order:
   - `UseEmbeddingGenerator(...)` (instance or factory).
   - A keyed service, when a key is configured (`UseEmbeddingGeneratorKey` or else `Embedding.GeneratorKey`). **A configured key is exclusive:** if no service is registered with that key, it throws at once. It never falls back to the cache-name key or the unkeyed generator.
   - Only when no key is set: a keyed service whose key equals the cache name, then the unkeyed `IEmbeddingGenerator<string, Embedding<float>>`.
3. If none is found it throws, listing everything it tried.

When a generator is used, the identity is computed like this:

- Model id = `Embedding.ModelId` if set, otherwise the generator's metadata (`EmbeddingGeneratorMetadata.DefaultModelId`).
- Dimensions = `Embedding.Dimensions` if set, otherwise the metadata's `DefaultModelDimensions`.
- If config and metadata **disagree**, it throws `InvalidOperationException` (model id compared ordinally).
- A blank model id throws. It is "never guessed", because the model id is part of the cache scope.
- Dimensions that are missing or not above zero throw, telling you to set `Embedding:Dimensions`.

To use a non-MEAI embedder (for example a local ONNX model), implement `IEmbedder` and register it with `UseEmbedder`. A different resolution rule altogether means replacing `IEmbedderResolver`.

## Replaceable services

Register your own implementation **before** `AddSemdis`. The default uses `TryAdd`, so yours stays.

| Interface | Default | How to replace |
|---|---|---|
| `ISemdisStoreFactory` | `InMemoryStoreFactory` | `AddSingleton<ISemdisStoreFactory, Mine>()` before `AddSemdis`. It becomes the default store of every cache that does not call `UseStore` or `UseInMemory`. |
| `IStoreCapabilityValidator` | `StoreCapabilityValidator` | `AddSingleton<IStoreCapabilityValidator, Mine>()`. |
| `IQuestionNormalizerFactory` | `QuestionNormalizerFactory` | `services.AddSingleton<IQuestionNormalizerFactory, Mine>()` before `AddSemdis`. The interface is in `Semdis.Abstractions.Interfaces` (it moved there from `Semdis.InMemory`) and is marked experimental. |
| `IEmbedderResolver` | `EmbedderResolver` | `AddSingleton<IEmbedderResolver, Mine>()`, or subclass `EmbedderResolver` (its `Resolve` is virtual). |
| `ICacheComposer` | `CacheComposer` | `AddSingleton<ICacheComposer, Mine>()`, or subclass `CacheComposer` and override `Compose`. |
| `ISemdisCacheFactory` | `SemdisCacheFactory` | `AddSingleton<ISemdisCacheFactory, Mine>()`. `Create` and `ResolveUnkeyed` are virtual. |
| `ISemdisCacheProvider` | `SemdisCacheProvider` | `AddSingleton<ISemdisCacheProvider, Mine>()`. |
| `IExpirySweeper` | `ExpirySweeper`, only with `AddSweeper()` | `AddTransient<IExpirySweeper, Mine>()` before `AddSweeper()`. It must be transient: each cache gets its own. |
| `IEmbedderDecorator` | none; `AddCircuitBreaker()` adds `CircuitBreakerDecorator` | `AddSingleton<IEmbedderDecorator, Mine>()`. It adds to the embedder instead of replacing it, and you can register several. |
| unkeyed `ISemdisCache` | resolves via the factory | register your own `ISemdisCache` first. |
| `ISemdisRegistrations` | `SemdisRegistrations` | register an **instance** before `AddSemdis`: `AddSemdis` records caches into it before any container exists, so a type registration throws `InvalidOperationException`. |
| `IValidateOptions<SemdisCacheOptions>` | `SemdisCacheOptionsValidator` | add more validators; they run alongside the default. |
| `TimeProvider` | not registered by Semdis | register one for deterministic time (tests). If none is registered, `TimeProvider.System` is used. |

Not replaceable through `TryAdd` (they use plain `Add`): `IConfigureOptions<SemdisCacheOptions>` and `IValidateOptions<SemdisStartupCheck>`.

The default implementation classes (`SemdisBuilder`, `SemdisCacheBuilder`, `SemdisCacheFactory`, `SemdisCacheProvider`, `SemdisRegistrations`, `SemdisStartupValidator`, `CacheComposer`, `ComponentRegistry`, `EmbedderResolver`, `MeaiEmbedder`, `InMemoryStoreFactory`, `StoreCapabilityValidator`) are public and not sealed, and their key methods are virtual, so subclassing is an option. `SemdisCacheOptionsValidator.Validate` is not virtual.

`ISemdisStoreDecorator` is different: it adds to the store instead of replacing it, and you can register several. See [store decorators](#store-decorators).

Per-cache swaps (embedder, store, normalizer, vector index, eviction policy, size estimator, match guard) need no DI replacement. Use the builder's `Use*` methods.

## Startup validation

Mistakes should surface when the app starts, not on the first user request. Three checks cooperate:

1. **DataAnnotations.** `SemdisCacheOptions.SimilarityThreshold` has a `[Range]` attribute. Each cache is registered with `ValidateDataAnnotations().ValidateOnStart()`.
2. **`SemdisCacheOptionsValidator`** (`src/Semdis/SemdisCacheOptionsValidator.cs`). It collects **all** failures, each naming the cache. It checks: threshold required, above 0 and at most 1; `ExactMatch` is a defined value; `TimeToLive` positive or infinite; limits positive when set; `MaxEntryBytes` not above `MaxBytes`; `MaxTenantShare` above 0 and at most 1, with a limit to take a share of, and at least one entry.
3. **`SemdisStartupValidator`** (`src/Semdis/DependencyInjection/SemdisStartupValidator.cs`), triggered through the marker type `SemdisStartupCheck`. For each registered cache it calls `ISemdisCacheProvider.GetCache(name)`, which forces composition: embedder resolution, component factories, the store capability check and store creation. A failure becomes "Semdis cache 'x' failed to start: ...". Option-value failures are skipped here because check 2 already reports them with the cache name.

> `ValidateOnStart` runs only in a host that runs the startup validators, which the .NET Generic Host does. With a bare `ServiceCollection.BuildServiceProvider()` (as the sample does) nothing runs at startup, and the same errors appear on the **first resolve** of the cache instead.

## Where things live

| Folder in `src/Semdis/` | Namespace | Holds |
|---|---|---|
| `DependencyInjection/` | `Semdis.DependencyInjection` | builders, registrations, factory, provider, startup validator, `AddMetrics`, `AddSweeper`, `AddCircuitBreaker` |
| `Composition/` | `Semdis.Composition` | `CacheComposer`, `ComponentRegistry`, the two context records |
| `Stores/` | `Semdis.Stores` | `InMemoryStoreFactory`, `ComposedStoreCreationContext`, `StoreCapabilityValidator` |
| `Embeddings/` | `Semdis.Embeddings` | `EmbedderResolver`, `MeaiEmbedder` |
| `Telemetry/` | `Semdis.Telemetry` | `MeteredStore`, `MetricsStoreDecorator`, `SemdisCacheTelemetry` |
| `Sweeping/` | `Semdis.Sweeping` | `ExpirySweeper` |
| `Resilience/` | `Semdis.Resilience` | `CircuitBreakerStore`, `CircuitBreakerEmbedder`, `CircuitBreakerDecorator`, `CircuitOpenException`, `CallDeadline` |
| `Concurrency/` | `Semdis.Concurrency` | `SharedCalls` (internal): the running misses of a cache with `ShareConcurrentMisses` on |
| `Calibration/` | `Semdis.Calibration` | `ThresholdCalibrator`, `LabelledMatch`, `ThresholdCalibration`, `ThresholdCalibrationStatus`. Not registered: create it with `new` ([how to use it](../../guides/choosing-a-threshold.md#calibrate-with-your-own-traffic)) |
| `Interfaces/` | `Semdis.Interfaces` | `ISemdisBuilder`, `ISemdisCacheBuilder`, `ICacheComposer`, `IComponentRegistry`, `IStoreCapabilityValidator`, `IEmbedderResolver`, `ISemdisCacheFactory`, `ISemdisRegistrations`, `IRegisteredCacheBuilder`, `IExpirySweeper`, `IEmbedderDecorator`, `IThresholdCalibrator` |
| `Constants/` | `Semdis.Constants` | `SemdisConstants` (the one constants file) |
| root | `Semdis` | `SemdisCache`, `SemdisScopedCache`, the options classes, `SemdisCacheOptionsValidator` |

## Related

- [Components index](../README.md)
- [Configuration reference](../configuration/README.md): every option and default
- [Abstractions](../abstractions/README.md): the interfaces named on this page
- [Cache engine](../cache-engine/README.md): the `InMemoryStore` that the composer builds
- [Chat middleware](../chat-middleware/README.md): `AddSemdisChat` and `UseSemdis`
- [Telemetry](../telemetry/README.md) and [Dashboard](../dashboard/README.md): what `AddMetrics()` records and where to see it
- [Code flow](../../code-flow/README.md): the runtime path of a lookup
- [Extending Semdis](../../extending/README.md): adding embedders, stores and other parts
- [Engineering rules](../../engineering/README.md): why interfaces, constants and namespaces are laid out this way
