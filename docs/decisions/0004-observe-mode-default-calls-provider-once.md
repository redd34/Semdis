# ADR 0004: Observe mode is the default and must call the provider exactly once

**What this is:** the decision that the chat middleware starts in a passive mode that measures what the cache would do, never changes the caller's result, and always calls the real provider exactly once. Read it before you change anything in `src/Semdis.Extensions.AI/Runtime/` or add a new chat mode.

- **Status:** Accepted. Introduced with the chat middleware, commit `8f0adef` (2026-12-16).

## Context

A semantic cache that returns a stored answer can return a wrong answer. Teams adopting it need evidence first: "how often would this have hit, and how much would it have saved?". Putting a cache that can alter responses into a production path on day one is a hard sell, and a bug in it would be user-visible.

## Decision

- `SemdisChatMode` has three values: `Bypass` (transparent pass-through, no cache, embedding or resolver work), `Observe` and, since [ADR 0012](0012-serve-mode.md), `Serve`. The default is `Observe` (`ChatConstants.Defaults.Options.Mode`). Source: `src/Semdis.Extensions.AI/Options/SemdisChatMode.cs`.
- In Observe mode, `ObserveChatHandler` calls the inner `IChatClient` **exactly once on every path**, with the caller's own cancellation token. The response is returned as the same instance (non-streaming), streaming updates are passed through untouched, and provider exceptions propagate unchanged. No cached answer is ever returned.
- The cache probe (scope resolution, exact lookup, embedding after an exact miss, semantic lookup) runs **concurrently** with the provider call. The probe is started on the thread pool (`Task.Run` in `ObserveSession.StartProbe`), so the provider call begins before any synchronous resolver, store or embedder work. (Amended: the first version started the probe with `await Task.Yield()`, which could still run that work on a captured synchronization context, and on the caller's thread in Serve and sequential mode.) The option is `ConcurrentProbe`, default `true`.
- **Amended 2026-12-28:** nobody waits for a concurrent probe while the provider is running, so its embedding stage may take up to `Timeouts.ObserveEmbedding` (5 seconds) instead of `Timeouts.Embedding` (300 ms). With the short deadline a slow embedder made Observe measure nothing. The probe is still cancelled `MaxPostProviderWait` after the provider has answered. It never goes on after the response: a scope resolver may read the current request, and after the response that can be the request of someone else.
- The cache is never the reason a request fails. Every stage has a deadline; failures and timeouts fall through to the provider and are counted (`semdis.chat.fallbacks`). The provider is never retried.
- On a would-miss, Observe stores only complete answers that finished with `Stop` (the default admission policy), so later traffic can be measured. Entries are tagged `semdis:observe`.
- Mode is read on each call, so a configuration reload switches it live. A reload that fails validation keeps the last good options.
- Tests pin the promise: for example `rig.Inner.Calls` is asserted to be 1 in `ObserveP1Tests`, cancellation and failure-isolation tests cover the other paths, and `BypassZeroWorkTests` proves Bypass does no cache work.

> **Serve mode now exists** (opt in), described in [ADR 0012](0012-serve-mode.md). It is an additive value with its own handler that extends `ObserveChatHandler` through one pre-provider hook. **Observe is unchanged**: with the hook returning nothing it follows exactly the path described here, and it is still the default.

## Consequences

- Adoption is safe: turn it on, read the `WouldHit*` outcomes and the `semdis.chat.tokens{semdis.outcome=would_hit}` metric, then decide.
- Observe still writes real entries to the cache, so the README advises a dedicated cache name.
- Observe adds close to zero latency because of the concurrent probe, but it does cost memory and embedding calls. Bypass is the off switch.
- `Serve` is a separate, opt-in value. It must not change what Observe does, so the existing tests keep holding. They did not change when Serve was added, except two configuration tests that used `Serve` as their example of an invalid mode value and now use another one.
- Any new code path in Observe must keep the "exactly once" property. That includes error paths, cancellation and timeouts.

## Related

- [Components: chat middleware](../components/chat-middleware/README.md)
- [Code flow](../code-flow/README.md)
- [Testing](../engineering/testing.md)
- [ADR 0009](0009-unset-temperature-defaults-to-bypass.md), [ADR 0008](0008-durable-agents-semdis-in-the-agent-chat-client.md)
- [Decisions index](README.md)
