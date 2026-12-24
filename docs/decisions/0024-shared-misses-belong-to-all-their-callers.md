# ADR 0024: A shared miss belongs to all its callers

**What this is:** the decision on what `ShareConcurrentMisses` shares between concurrent identical `GetOrCreateAsync` calls, and who can cancel the shared call. Read it before you change when calls are joined, or before you share provider calls in the chat middleware.

- **Status:** Accepted.

## Context

When N callers ask the same new question at the same moment, each one embeds it and calls the factory, and each result replaces the last (issue #26). The factory is usually a paid model call. The issue left three points open: the key, what a cancelled caller does to the others, and what happens across processes that share a database.

## Decision

- **An option of the cache**, `SemdisCacheOptions.ShareConcurrentMisses`, off by default. It needs no new public type, and binds from configuration like the other options.
- **The key is the scope, the storage key and the scope version.** `IQuestionNormalizer.GetStorageKey` makes two questions equal exactly when the exact lookup does, because the normalizer is the one the store uses: the default one, unless the store supports `ComponentOverrides`. The version is there because without it a caller that arrives after an invalidation would get an answer from before it. Every caller reads the version first anyway, so this costs nothing.
- **Callers join after their own exact lookup.** A hit stays as cheap as before. The shared part is the embedding, the semantic lookup, the factory and the write.
- **The call belongs to all its callers.** The factory gets a token of the call, not of the first caller. A caller that cancels leaves at once. When the last one leaves, the call is cancelled.
- **Nobody joins a call that a caller has given up on.** The first caller that cancels removes the call from the table, and those still waiting keep it. The table cannot tell a user who left from a deadline that passed. If new callers kept joining, one hanging call on a popular question would fail every caller for as long as their requests overlap, and no deadline would reach the embedder, the store or the factory.
- **A paid answer is still returned.** A caller that cancels after the factory has returned waits for the write and gets the answer, as [ADR 0014](0014-async-store-contract.md) promises.
- **A failure reaches every caller that waits and is not remembered.** The call leaves the table before its task ends, so whoever sees the failure can try again at once.
- **An entry is in the table only while its call runs and no caller has given up on it.** The table needs no limit, timer or cleanup.
- **One process only.** With a database store, each process still makes its own call. Sharing across processes needs a lock or lease in the store, with a time limit for a holder that dies. That is a change to the store contract for a gain of at most one call for each process.

**The chat middleware is not covered.** In Observe mode it promises to call the provider exactly once for each request and to return that same response ([ADR 0004](0004-observe-mode-default-calls-provider-once.md)). In Serve mode every request that is not served calls the provider exactly once ([ADR 0012](0012-serve-mode.md)). A shared answer would also be text only, before admission has accepted it, and would need its own rules for streaming and for the hit verifier.

Rejected: `HybridCache` or another package (a new dependency, and it has its own store), a table of semaphores (each waiter would take its turn and look up again, and the entries need cleanup), and joining before the exact lookup (every hit would pay for the table).

## Consequences

- The factory can outlive the request that started it, so it must not use services that end with that request.
- Each caller that cancels can cost one more factory call, if the question is asked again before the old call ends.
- Callers that joined a hanging call before the first of them gave up all wait until their own deadline. A circuit breaker counts that call as one failure, when the last of them leaves, if it was [too slow](0023-circuit-breakers-count-cancelled-calls.md).
- The factory, state, tags and time to live of the first caller are used for everyone. Without sharing, those of the last writer won.
- A factory that asks the same cache the same question in the same scope waits for itself.
- The shared call runs on the thread pool, so a factory that blocks does not hold up the other callers.
- A caller that comes just after a call has ended can have missed its write in the exact lookup. Its semantic lookup normally finds the answer, for one more embedding.
- With `ShareConcurrentMisses` on, a normalizer that does not support `GetStorageKey` fails when the cache is created.
- A custom `ICacheComposer`, or a `SemdisCache` built with its constructor, does not share misses.

## Related

- [Hosting and DI: sharing concurrent misses](../components/hosting-and-di/README.md#sharing-concurrent-misses)
- [Configuration](../components/configuration/README.md#semdiscacheoptions)
- [ADR 0012: Serve mode](0012-serve-mode.md)
- [ADR 0014: the store contract is asynchronous](0014-async-store-contract.md)
- [Decisions index](README.md)
