# ADR 0012: Serve mode answers from the cache when you opt in

**What this is:** the decision to add a third chat mode, `Serve`, that returns a cached answer on a verified hit and does not call the provider. Read it before you change `src/Semdis.Extensions.AI/Runtime/ServeChatHandler.cs`, the replay code, or the way the middleware stores answers.

- **Status:** Accepted.

## Context

[ADR 0004](0004-observe-mode-default-calls-provider-once.md) made Observe the default: measure first, never change an answer. After measuring, a team needs a way to actually save the provider call. The risks are now user-visible: a stale or wrong cached answer is shown to a person. The same calls must stay safe: the cache must never be the reason a request fails or gets slow, and the provider must still be called exactly once whenever it is called.

## Decision

- **A new mode, `SemdisChatMode.Serve = 2`**, opt in per cache. Observe stays the default and is unchanged.
- **Serve is Observe plus one hook, not a copy.** `ServeChatHandler` derives from `ObserveChatHandler` and overrides only `TryServeAsync`, which runs right after the probe starts. The provider call, the exactly-once guarantee, admission, stream capture and failure paths are inherited, so Observe's tests keep guarding them. With the hook returning nothing, Observe's code path is the same as before.
- **What is rebuilt.** Observe stores only `CachedResponse(text)`, and the default admission policy admits only a single assistant message, text only, finish reason `Stop`, no continuation token. Text is therefore enough to rebuild a faithful answer, so the stored format did not change. A served `ChatResponse` is one assistant message with the cached text and finish reason `Stop`. It has **no** usage, model id, response id or timestamp: they were not stored, and inventing them would mislead the observability middleware above Semdis. Reasoning content, author names and raw provider representations are dropped by design.
- **A served response is marked.** `ChatResponse.AdditionalProperties` gets `semdis.served = true` and `semdis.served.match = "exact" | "semantic"` (names in `ChatConstants.ServedMarker`). Streaming puts the same properties on the first update, and `ToChatResponse` merges them. Similarity is not exposed to the caller; observers get it.
- **One budget.** In Serve the probe is awaited under `TotalPreProviderBudget` (400 ms) and `ConcurrentProbe` is ignored, because the answer is needed first. The probe runs on the thread pool in every mode and the budget is counted from the start of the request, so a store, embedder or scope resolver that blocks its thread cannot stretch the wait; a probe that finishes after the budget is not used. The verifier runs inside the same budget and gets the smaller of `Timeouts.Verifier` (100 ms) and what is left. If nothing is left it is not called and the hit is rejected (`budget_exhausted`). The worst-case extra delay before the provider is `TotalPreProviderBudget`, with or without a verifier. Storing a fresh answer after a miss adds at most `Timeouts.Admission` (100 ms), as in Observe. A custom replay factory runs on the caller's thread, and if it fails, its time before the provider fallback is not covered by the budget. The budget is paid once: `BeforeProviderAsync` does not wait again.
- **The verifier fails closed.** `IChatHitVerifier` (in `Interfaces/`, with `ChatHitVerifierBase`) is optional; the default is none. Reject, exception and timeout all turn the hit into a miss: the provider is called once and the outcome is `HitRejected` with a code (`verifier_rejected` or the verdict's own code cut to 64 characters, `verifier_timeout`, `verifier_error`). The call is run off the caller's stack and raced against the clock, so a verifier that ignores its token cannot hold the caller up. Timeout and error also count as a fallback at stage `verifier`. Caller cancellation still propagates. Known risk: a verifier that ignores its token keeps running on the thread pool after the timeout, and there is no cap on how many such calls are in flight. Verifier authors must honour the token; a cap on in-flight verifier calls is future work.
- **A rejected hit is not re-admitted.** The probe has no vector for an exact hit, and replacing a possibly good entry on one verifier decision is risky. A persistently rejected entry therefore costs one verifier call per request until it expires or the scope is invalidated.
- **Outcomes.** New kinds `ServedExact`, `ServedSemantic`, `HitRejected`. A real miss in Serve keeps the kind `WouldMiss`; the metric tag `semdis.mode=serve` tells it apart from Observe's hypothetical miss (the `would_` prefix is odd in Serve, and this is documented). The rejection code is a property of the outcome for observers and logs and is **never a metric tag**, because verifier codes are unbounded.
- **Admission in Serve.** A miss is admitted through the same path, with the tag `semdis:serve`. The mode guard changed from "skip unless Observe" to "skip if the mode flipped to Bypass", which is identical for existing Observe behaviour. Entries written earlier in Observe are served after you switch (a warm start).
- **Streaming.** A hit is replayed as chunked updates (`ReplayChunkChars`, 32 by default, never splitting a surrogate pair); the outcome is published before the first update. A miss streams from the provider and is admitted only after a clean end, so failed, cancelled, abandoned and truncated streams are never stored. `ObserveStreaming = false` still bypasses streaming in every mode; the option keeps its name so existing configuration keeps working.
- **Replay is a seam.** `IChatReplayFactory` builds the response and the updates; `ChatReplayFactory` is the default.
- **Not decided here.** `UnsetTemperature` stays `Bypass` ([ADR 0009](0009-unset-temperature-defaults-to-bypass.md) is still open), so a pipeline that never sets a temperature is never served.

> **PLANNED - not built yet:** a per-hit staleness policy, token-savings metrics for served hits (they would need stored usage), re-admitting a fresh answer after a rejection, serving non-text or multi-message answers, and built-in verifiers.

## Consequences

- **Serve is only as safe as the scope.** Entries are keyed by tenant, authorization scope, knowledge revision and the request fingerprint, with no user dimension, and the key is the question text. So before enabling Serve, the authorization scope must separate every audience that may get a different answer (per-user data needs a per-user scope or must bypass), and personal or stateful questions must not be served. A refusal that finishes with `Stop` is cached like an answer, and questions longer than the embedding model's input window can collide. We recommend a hit verifier and a stricter `ServeSimilarityThreshold`. That option was added after this decision: a semantic hit below it is not served (`HitRejected`, `below_serve_threshold`), exact hits are not affected, and it cannot be below the cache's threshold when the middleware can read that threshold. Over a cache without engine access a lower value simply has no effect.
- Serving is a deliberate step: read the Observe numbers, then switch one cache to Serve. The docs say so on every page that mentions it.
- The code that guards "provider exactly once" is shared, so Observe and Serve cannot drift apart. The price is that `ObserveSession` has a few Serve-aware members (`AwaitProbeAsync`, `MarkServed`, `MarkHitRejected`), and `ChatProbe` now carries the matched `CacheEntry`.
- Served calls look like zero-token calls to OpenTelemetry middleware placed above Semdis. This is correct, and worth knowing when you read cost dashboards.
- A custom admission policy that admits other shapes still serves text only. Keep the default policy when you serve.
- The new public surface (`IChatHitVerifier`, `IChatReplayFactory`, `ChatHitVerifierBase`, the record structs, the new options and enum values) is recorded in `PublicAPI.Unshipped.txt`, and `ChatHitVerifierBase` is registered in the architecture tests.

## Related

- [Components: chat middleware, Serve mode](../components/chat-middleware/README.md#serve-mode)
- [Code flow 11](../code-flow/README.md#11-chat-middleware-serve-mode)
- [Configuration](../components/configuration/README.md), [Telemetry](../components/telemetry/README.md)
- [Extending: hit verifier](../extending/chat-policies.md#hit-verifier-and-serve-mode)
- [ADR 0004](0004-observe-mode-default-calls-provider-once.md), [ADR 0009](0009-unset-temperature-defaults-to-bypass.md)
- [Decisions index](README.md)
