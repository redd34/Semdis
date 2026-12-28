# ADR 0023: Circuit breakers wrap the store and the embedder, and count cancelled calls that were too slow

**What this is:** the decision to put the circuit breakers of `AddCircuitBreaker()` in wrappers around each cache's store and embedder, and what they count as a failure. Read it before you change what opens a circuit, or before you wrap an embedder.

- **Status:** Accepted.

## Context

A failing embedder or store was tried again on every request. The chat middleware bounds each try with a timeout, but in an outage every request paid that timeout (issue #31).

The timeouts live in the chat middleware or in the caller's code. The store and the embedder see only a cancelled token, and a token does not say whether a deadline or a user cancelled it. Some calls ignore the token and never return.

## Decision

- **Wrap both dependencies.** `CircuitBreakerStore` uses the store decorator of [ADR 0016](0016-cache-metrics-as-an-opt-in-store-decorator.md). The embedder had no such plug-in point, so `IEmbedderDecorator` (experimental) adds the same one for it. The cache facade needs no change.
- **Refuse by throwing.** A refused call throws `CircuitOpenException`. Every caller already handles a dependency that throws, so an open circuit is that same case without the wait. Reporting a miss instead would hide the outage, and would lead to a write that is refused too.
- **A cancelled call is a failure if it was too slow.** If no cancelled call counted, an outage that shows as timeouts would never open the circuit, and that is the case the issue is about. If all of them counted, users who leave would open the circuit of a healthy dependency. Two things say that a call was too slow:
  - **Its deadline passed.** The chat middleware knows its deadlines and announces each one in `CallDeadline.Current` (experimental), which flows with the call through any decorator. A caller that left, or a probe that was stopped, is then not a failure.
  - **It had run for `MinCancelledCallDuration`**, 1 second by default. Direct callers pass only a token, so this is a guess, and an option.
- **The rest of the cancelled calls count as nothing**, neither a failure nor an answer.
- **Judge a call when its token is cancelled, not when it ends**, so a call that hangs counts too. An answer that arrives after that does not count as a success, and neither does one from a call that held its thread until its deadline had passed.
- **Failures in a row, not a failure rate.** One answer starts the count again. This needs one number and no time window, and in an outage all calls fail.
- **The break starts with the probe.** After a break one call goes through, and the next break is counted from its start. A probe that never returns then only delays the next one.
- **Lookups and writes only.** Removals always reach the store. Someone who invalidates a scope or erases an entry needs it done, and the store may be back before the break ends. Compaction and statistics are not on the request path.
- **One circuit for each cache and dependency.** Caches that share a database each find out for themselves, with no shared state between them.
- **Opt-in**, because it changes the types that `SemdisCache.Store` and `SemdisCache.Embedder` return, and makes the cache unavailable for a short time after a dependency is back.

Rejected: a resilience library such as Polly (a new dependency for everyone, and it does not count a cancelled call as a failure by default), a breaker inside the chat middleware (it knows which cancellations are timeouts, but direct users of the cache would get nothing), a minimum duration alone (the default chat deadlines run from 25 ms to 300 ms, so no single value separates a timeout from a user who gave up), and having the middleware report its timeouts to the breaker (it would have to find the breaker behind any other decorator).

## Consequences

- In an outage only the first `FailureThreshold` requests, those already running, and one request per `BreakDuration` wait for a timeout.
- A direct caller with a timeout shorter than `MinCancelledCallDuration` gets no protection from calls that hang, until it lowers the option or sets `CallDeadline.Current`. A dependency that fails with an error is not affected.
- Users who cancel can still open a circuit if each of them waited longer than `MinCancelledCallDuration` and no other call was answered in between. For one break, `GetOrCreateAsync` then calls its factory without the cache ([ADR 0034](0034-a-cache-failure-is-a-miss-in-getorcreateasync.md)) and the other calls throw; a chat request never fails.
- A chat request whose whole probe is stopped, because `TotalPreProviderBudget` ran out or the provider was done first, does not count unless the deadline of the running stage has passed too. If you raise a stage deadline above that budget, a dependency that hangs in that stage may not open its circuit.
- **Amended 2026-12-28:** this is now the default for the embedder in Observe mode. Its deadline is `Timeouts.ObserveEmbedding` (5 seconds), and a model that answers sooner ends the probe. An embedder that hangs then counts only when the call ran for `MinCancelledCallDuration`. With a faster model the circuit stays closed, and each request waits up to `MaxPostProviderWait`.
- Each chat stage allocates one small object and its execution context, with or without a circuit breaker.
- A dependency that fails only some calls, or a store whose semantic search alone is broken, does not open its circuit.
- `CacheComposer` has one more optional constructor argument. Source stays compatible, but code compiled against an older preview must be rebuilt. A custom `ICacheComposer` must apply the embedder decorators itself.

## Related

- [Hosting and DI: circuit breakers](../components/hosting-and-di/README.md#circuit-breakers)
- [Configuration](../components/configuration/README.md#semdiscircuitbreakeroptions)
- [ADR 0016: cache metrics are an opt-in store decorator](0016-cache-metrics-as-an-opt-in-store-decorator.md)
- [Decisions index](README.md)
