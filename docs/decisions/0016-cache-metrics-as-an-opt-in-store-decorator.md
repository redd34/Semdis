# ADR 0016: Cache metrics are an opt-in store decorator

**What this is:** the decision to measure caches by wrapping their store, through a small plug-in point called `ISemdisStoreDecorator`, and to do it only when `AddMetrics()` is called. Read it before you add an instrument, wrap a store, or ask why metrics are not on by default.

- **Status:** Accepted.

## Context

Only the chat middleware had metrics. An app that calls the cache directly could not see its hit rate, lookup time or size.

Three things limit where the measuring can go. The in-memory engine is frozen ([ADR 0007](0007-core-engine-frozen-until-redesign.md)), so it cannot record anything itself. Every store must be covered, including stores written outside this repository. And an exact hit takes about 50 ns, so measuring must cost next to nothing when nobody listens.

## Decision

- **Measure at the store.** `MeteredStore` (`src/Semdis/Telemetry/MeteredStore.cs`) implements `ISemdisStore` and passes every call to the real store. One class covers every store, the facade and the chat middleware, because all of them go through that contract.
- **A general plug-in point, not a special case.** `ISemdisStoreDecorator` (`Semdis.Abstractions`, experimental) has one method, `Decorate`. `CacheComposer` calls every registered decorator right after the store is created, in registration order, so the last one registered is the outermost. `AddMetrics()` registers one of them.
- **No base class.** [ADR 0003](0003-public-types-behind-interfaces-with-base-classes.md) gives the main extension points a `<Concept>Base` class. This one gets none, like `IMatchGuard`: it is a single method with no shared behaviour to inherit, so a base class would be empty.
- **Opt-in.** Wrapping changes the type that `SemdisCache.Store` returns. Code that checks for `InMemoryStore` would break if metrics were on by default. With `AddMetrics()` the real store is `MeteredStore.Inner`.
- **The same meter name as the chat middleware**, `Semdis`, so one `AddMeter("Semdis")` finds both. They are two `Meter` objects, because the `Semdis` package cannot depend on the chat package.
- **Errors have their own counter.** `GetOrCreateAsync` and the chat middleware first ask the store for the scope version. With the database down that call fails and no lookup ever runs, so an error count made from lookups would stay at zero.
- **Size only where it is cheap.** Entry count and size are read only from stores that report `StoreCapabilities.SizeLimits`. The PostgreSQL store does not: its `GetStatsAsync` scans the whole table, which a monitoring tool must never cause.

Measuring anywhere else would miss something. Instruments inside each store would have to be repeated by every provider, and the engine is frozen. Measuring in the facade would miss the chat middleware, which talks to the store directly.

## Consequences

- Any store can be measured with one line, and other wrappers, such as logging or fault injection, can use the same plug-in point.
- With nobody listening, a lookup only checks whether the instruments are on and calls the inner store. The measured cost is in [benchmarks](../engineering/benchmarks.md#metrics-overhead).
- A store cannot say why entries left, so evictions, and expired entries dropped by a later write, are not counted.
- `StoreAsync` does not report whether it replaced an entry, so it always counts as `stored`.
- `CacheComposer` has a new optional constructor argument. Source stays compatible, but code compiled against an older preview must be rebuilt. A custom `ICacheComposer` must apply the decorators itself.

## Related

- [Telemetry](../components/telemetry/README.md#cache-metrics)
- [Hosting and DI: store decorators](../components/hosting-and-di/README.md#store-decorators)
- [ADR 0011: store factory and capability flags](0011-store-factory-and-capabilities.md)
- [ADR 0017: dashboard safety defaults](0017-dashboard-safety-defaults.md)
- [Decisions index](README.md)
