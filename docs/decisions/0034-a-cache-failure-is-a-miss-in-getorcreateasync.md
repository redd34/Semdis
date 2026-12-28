# ADR 0034: A cache failure is a miss in GetOrCreateAsync

**What this is:** the decision that `GetOrCreateAsync` calls the factory when the store or the embedder fails, instead of throwing. Read it before you change what happens in an outage, or when you ask why a failing cache shows no errors to the caller.

- **Status:** Accepted. It answers the roadmap's open question on `FailureMode.Throw`.

## Context

The chat middleware never fails a request because of the cache. `GetOrCreateAsync` did: when the database or the embedding service was down it threw, although the factory in the same call could have answered. A cache is an optional part, so an outage of it should cost money and time, not answers.

Going on in silence has a price of its own. Every call then pays the provider, and a mistake in the setup, such as a missing table, looks like a cache that never hits.

## Decision

- **A failure of the version read, the exact lookup, the embedding or the semantic lookup is a miss.** The factory runs and its answer is returned.
- **After a failure, the call does no more cache work.** It stores nothing, so it waits for at most one failing operation. Without a version from before the factory, a write could also bring back data that was invalidated.
- **After a failed version read or exact lookup, the factory call is not shared** with `ShareConcurrentMisses`. A shared call is found by its scope version ([ADR 0024](0024-shared-misses-belong-to-all-their-callers.md)). Without one, a caller could get an answer that was started before an invalidation. After a failed embedding or semantic lookup the version is known, and callers still share.
- **Always thrown:** what the factory throws, cancellation by the caller, `OutOfMemoryException` and `InsufficientExecutionStackException`. A dependency that times out by itself is a failure like any other.
- **`ArgumentException` of the version read or the exact lookup is thrown too.** It says that the input is wrong, such as a question of only white space, as it does for the [circuit breaker](0023-circuit-breakers-count-cancelled-calls.md). As a miss, it would cost an uncached provider call every time. After the embedding it is a miss, because there a bad vector of the model gives the same exception.
- **Every failure is reported**, also one while storing the answer: the counter `semdis.cache.fallbacks` and the option `OnCacheFailure`. The counter does not need `AddMetrics()`. There is no log, because the `Semdis` package has no logging dependency.
- **`ThrowOnCacheFailure` brings the old behaviour back**, per cache. A failure while storing is not thrown even then, because the answer is paid for ([ADR 0014](0014-async-store-contract.md)).
- **The other calls still throw.** `GetAsync`, `SetAsync` and the removals have no factory that could answer.

The code is in `src/Semdis/SemdisScopedCache.cs`.

Rejected:

- **Off by default.** Most people would find the option after their first outage.
- **A mode with several values** (`FailureMode`). Two behaviours need one switch.
- **Storing the answer after a failed lookup.** It would wait for the failing dependency a second time.
- **Retries and a time limit for each stage.** A driver has its own, and a circuit breaker ends the waiting.

## Consequences

- An outage of the cache no longer fails a request. It shows in the bill, in the latency and in the counter, so watch the counter or set `OnCacheFailure`.
- **Mistakes in the setup are quieter.** A vector of the wrong length or a missing table used to throw on the first call. Now every call pays for its answer.
- Without a [circuit breaker](../components/hosting-and-di/README.md#circuit-breakers), each call first waits until the driver gives up.
- While the store is down, `ShareConcurrentMisses` does not limit the factory calls.
- Code that caught the exception of `GetOrCreateAsync` to call its model itself still works, but no longer runs.

## Related

- [Hosting and DI: when the cache fails](../components/hosting-and-di/README.md#when-the-cache-fails)
- [Telemetry: calls that went on without the cache](../components/telemetry/README.md#calls-that-went-on-without-the-cache)
- [ADR 0023: circuit breakers](0023-circuit-breakers-count-cancelled-calls.md)
- [Decisions index](README.md)
