# ADR 0023: Circuit breakers wrap the store and the embedder, and count cancelled calls

**What this is:** the decision to put the circuit breakers of `AddCircuitBreaker()` in wrappers around each cache's store and embedder, and what they count as a failure. Read it before you change what opens a circuit, or before you wrap an embedder.

- **Status:** Accepted.

## Context

A failing embedder or store was tried again on every request. The chat middleware bounds each try with a timeout, but in an outage every request paid that timeout (issue #31).

The timeouts live in the chat middleware or in the caller's code. The store and the embedder see only a cancelled token, and a token does not say whether a deadline or a user cancelled it. Some calls ignore the token and never return.

## Decision

- **Wrap both dependencies.** `CircuitBreakerStore` uses the store decorator of [ADR 0016](0016-cache-metrics-as-an-opt-in-store-decorator.md). The embedder had no such plug-in point, so `IEmbedderDecorator` (experimental) adds the same one for it. The cache facade and the chat middleware need no change.
- **Refuse by throwing.** A refused call throws `CircuitOpenException`. Every caller already handles a dependency that throws, so an open circuit is that same case without the wait. Reporting a miss instead would hide the outage, and would lead to a write that is refused too.
- **A cancelled call is a failure.** If it were not, an outage that shows as timeouts would never open the circuit, and that is the case the issue is about. The failure is recorded when the token is cancelled, not when the call ends, so a call that hangs counts too. An answer that arrives after that is too late and does not count as a success.
- **Failures in a row, not a failure rate.** One answer starts the count again. This needs one number and no time window, and in an outage all calls fail.
- **The break starts with the probe.** After a break one call goes through, and the next break is counted from its start. A probe that never returns then only delays the next one.
- **Lookups and writes only.** Removals always reach the store. Someone who invalidates a scope or erases an entry needs it done, and the store may be back before the break ends. Compaction and statistics are not on the request path.
- **One circuit for each cache and dependency.** Caches that share a database each find out for themselves, with no shared state between them.
- **Opt-in**, because it changes the types that `SemdisCache.Store` and `SemdisCache.Embedder` return, and makes the cache unavailable for a short time after a dependency is back.

Rejected: a resilience library such as Polly (a new dependency for everyone, and it does not count a cancelled call as a failure by default), a breaker inside the chat middleware (it knows which cancellations are timeouts, but direct users of the cache would get nothing), and a minimum duration below which a cancelled call does not count (the default deadlines run from 25 ms to 300 ms, so no single value separates a timeout from a user who gave up).

## Consequences

- In an outage only the first `FailureThreshold` requests, those already running, and one request per `BreakDuration` wait for a timeout.
- Users who cancel can open a circuit if no other call is answered in between. The cost is one break without the cache, never a failed chat request.
- The chat middleware cancels healthy calls as well. In Observe mode it stops a probe that is still running when the provider fails, or `MaxPostProviderWait` after the provider has answered. A provider that fails quickly `FailureThreshold` times in a row, such as with a rate limit, can therefore open the circuit of a healthy embedder or store. The cost is the same break without the cache. Avoiding it would need a way for the middleware to tell the breaker why it cancelled.
- A dependency that fails only some calls, or a store whose semantic search alone is broken, does not open its circuit.
- `CacheComposer` has one more optional constructor argument. Source stays compatible, but code compiled against an older preview must be rebuilt. A custom `ICacheComposer` must apply the embedder decorators itself.

## Related

- [Hosting and DI: circuit breakers](../components/hosting-and-di/README.md#circuit-breakers)
- [Configuration](../components/configuration/README.md#semdiscircuitbreakeroptions)
- [ADR 0016: cache metrics are an opt-in store decorator](0016-cache-metrics-as-an-opt-in-store-decorator.md)
- [Decisions index](README.md)
