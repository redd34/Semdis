# ADR 0004: Observe mode is the default and must call the provider exactly once

**What this is:** the decision that the chat middleware starts in a passive mode that measures what the cache would do, never changes the caller's result, and always calls the real provider exactly once. Read it before you change anything in `src/Semdis.Extensions.AI/Runtime/` or add a new chat mode.

- **Status:** Accepted. Introduced with the chat middleware, commit `8f0adef` (2026-12-16).

## Context

A semantic cache that returns a stored answer can return a wrong answer. Teams adopting it need evidence first: "how often would this have hit, and how much would it have saved?". Putting a cache that can alter responses into a production path on day one is a hard sell, and a bug in it would be user-visible.

## Decision

- `SemdisChatMode` has two values today: `Bypass` (transparent pass-through, no cache, embedding or resolver work) and `Observe`. The default is `Observe` (`ChatConstants.Defaults.Options.Mode`). Source: `src/Semdis.Extensions.AI/Options/SemdisChatMode.cs`.
- In Observe mode, `ObserveChatHandler` calls the inner `IChatClient` **exactly once on every path**, with the caller's own cancellation token. The response is returned as the same instance (non-streaming), streaming updates are passed through untouched, and provider exceptions propagate unchanged. No cached answer is ever returned.
- The cache probe (scope resolution, exact lookup, embedding after an exact miss, semantic lookup) runs **concurrently** with the provider call. `ChatProbeRunner` starts with `await Task.Yield()` so the provider call begins before any synchronous resolver, store or embedder work. The option is `ConcurrentProbe`, default `true`.
- The cache is never the reason a request fails. Every stage has a deadline; failures and timeouts fall through to the provider and are counted (`semdis.chat.fallbacks`). The provider is never retried.
- On a would-miss, Observe stores only complete answers that finished with `Stop` (the default admission policy), so later traffic can be measured. Entries are tagged `semdis:observe`.
- Mode is read on each call, so a configuration reload switches it live. A reload that fails validation keeps the last good options.
- Tests pin the promise: for example `rig.Inner.Calls` is asserted to be 1 in `ObserveP1Tests`, cancellation and failure-isolation tests cover the other paths, and `BypassZeroWorkTests` proves Bypass does no cache work.

> **PLANNED - not built yet:** a `Serve` mode that returns cached answers, including streaming replay. The enum comment says "Serve arrives in a later phase as an additive value". Nothing in the code serves a cached answer today.

## Consequences

- Adoption is safe: turn it on, read the `WouldHit*` outcomes and the `semdis.chat.tokens{semdis.outcome=would_hit}` metric, then decide.
- Observe still writes real entries to the cache, so the README advises a dedicated cache name.
- Observe adds close to zero latency because of the concurrent probe, but it does cost memory and embedding calls. Bypass is the off switch.
- A future `Serve` mode has to be a new, opt-in value. It must not change what Observe does, so the existing tests keep holding.
- Any new code path in Observe must keep the "exactly once" property. That includes error paths, cancellation and timeouts.

## Related

- [Components: chat middleware](../components/chat-middleware/README.md)
- [Code flow](../code-flow/README.md)
- [Testing](../engineering/testing.md)
- [ADR 0009](0009-unset-temperature-defaults-to-bypass.md), [ADR 0008](0008-durable-agents-semdis-in-the-agent-chat-client.md)
- [Decisions index](README.md)
