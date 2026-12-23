# ADR 0022: The sweeper lives as long as the container, not as a hosted service

**What this is:** the decision that `AddSweeper()` starts one timer with each cache and stops it when the container is disposed, instead of registering an `IHostedService`. Read it before you change how the sweeper starts or stops, or before you add another background task to the `Semdis` package.

- **Status:** Accepted.

## Context

An expired entry is never returned, but it stays in memory or on disk until something removes it. The PostgreSQL store removes expired rows only in `CompactAsync`, and a read-mostly in-memory cache has few writes that clean up. Issue #30 asks for an optional hosted service that calls `CompactAsync` on a timer for each cache.

`IHostedService` is in the package `Microsoft.Extensions.Hosting.Abstractions`. The `Semdis` package does not reference it, nor `Microsoft.Extensions.Logging.Abstractions`, and we do not want every user of the cache to get a new dependency for an optional feature.

Two things that exist already cover what a hosted service would do. `SemdisStartupValidator` creates every registered cache when a .NET host starts. The host disposes the container when it shuts down.

## Decision

- **Start with the cache.** The keyed `ISemdisCache` registration in `SemdisBuilder.AddCache` starts an `IExpirySweeper` for the cache it has just created, if one is registered. Only `AddSweeper()` registers one.
- **Stop with the container.** `IExpirySweeper` is transient, so each cache gets its own, and the container tracks it. Containers dispose in reverse order of creation, so a sweeper stops before anything its store was built from, such as a database connection pool. `DisposeAsync` cancels a running sweep and waits for it.
- **One timer per cache.** A slow or failing cache then cannot delay the others, with no code to keep them apart.
- **It calls the cache, not the store**, so the removals are in the [cache metrics](0016-cache-metrics-as-an-opt-in-store-decorator.md) whether `AddMetrics()` comes before or after `AddSweeper()`.
- **Errors go to a callback**, `SemdisSweeperOptions.OnError`, because the package has no logger. The cache is tried again after the next interval.
- **Opt-in**, because it adds a timer and database work that existing users did not ask for.

Rejected: a reference to the hosting package (a new dependency for everyone), a separate package for one small class, putting it in `Semdis.Dashboard` (which can see `IHostedService`, but has nothing to do with expiry), and a store decorator (its place among the other decorators would decide whether the removals are measured).

## Consequences

- It also works in an application without a host. There the timer starts when a cache is first resolved.
- In a host, sweeps can still run while the hosted services stop, and end when the host disposes the container. The host's `ShutdownTimeout` does not cover that wait, so a store that ignores its cancellation token could hold up the exit. The conformance kit checks that stores obey it.
- An `ISemdisCache` that you register yourself, or build with `SemdisCache.Create`, is not swept.
- If the package gets a hosting dependency for another reason, the start and stop can move to a hosted service without a change to `AddSweeper()`.

## Related

- [Hosting and DI: removing expired entries on a timer](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer)
- [Configuration](../components/configuration/README.md#semdissweeperoptions)
- [ADR 0016: cache metrics are an opt-in store decorator](0016-cache-metrics-as-an-opt-in-store-decorator.md)
- [Decisions index](README.md)
