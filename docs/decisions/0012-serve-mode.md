# ADR 0012: Serve mode answers from the cache when you opt in

**What this is:** the decision to add a third chat mode, `Serve`, that returns a cached answer on a verified hit and does not call the provider. Read it before you change `src/Semdis.Extensions.AI/Runtime/ServeChatHandler.cs`, the replay code, or the way the middleware stores answers.

- **Status:** Accepted.

## Context

[ADR 0004](0004-observe-mode-default-calls-provider-once.md) made Observe the default: measure first, never change an answer. After measuring, a team needs a way to actually save the provider call. The risks are now user-visible: a stale or wrong cached answer is shown to a person. The same calls must stay safe: the cache must never be the reason a request fails or gets slow, and the provider must still be called exactly once whenever it is called.

## Decision

- **A new mode, `SemdisChatMode.Serve = 2`**, opt in per cache. Observe stays the default and is unchanged.
- **Serve is Observe plus one hook, not a copy.** `ServeChatHandler` derives from `ObserveChatHandler` and overrides only `TryServeAsync`, which runs right after the probe starts. The provider call, the exactly-once guarantee, admission, stream capture and failure paths are inherited, so Observe's tests keep guarding them. With the hook returning nothing, Observe's code path is the same as before.
- **What is rebuilt.** Observe stores only `CachedResponse(text)`, and the default admission policy admits only a single assistant message, text only, finish reason `Stop`, no continuation token, and since 2026-12-22 no conversation id and no annotations. (Since 2026-12-25 a cache that saves sources also gets answers with citations: [ADR 0026](0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md).) Text is therefore enough to rebuild a faithful answer, so the stored format did not change. A served `ChatResponse` is one assistant message with the cached text and finish reason `Stop`. It has **no** usage, model id, response id or timestamp: they would mislead the observability middleware above Semdis. (Since 2026-12-28 the [tokens are stored](#amendment-of-2026-12-28-the-tokens-of-an-answer-are-saved-with-it), and still not replayed.) Reasoning content, author names and raw provider representations are dropped by design.
- **A served response is marked.** `ChatResponse.AdditionalProperties` gets `semdis.served = true` and `semdis.served.match = "exact" | "semantic"` (names in `ChatConstants.ServedMarker`). Streaming puts the same properties on the first update, and `ToChatResponse` merges them. Similarity is not exposed to the caller; observers get it.
- **One budget.** In Serve the probe is awaited under `TotalPreProviderBudget` (400 ms) and `ConcurrentProbe` is ignored, because the answer is needed first. The probe runs on the thread pool in every mode and the budget is counted from the start of the request, so a store, embedder or scope resolver that blocks its thread cannot stretch the wait; a probe that finishes after the budget is not used. The verifier runs inside the same budget and gets the smaller of `Timeouts.Verifier` (100 ms) and what is left. If nothing is left it is not called and the hit is rejected (`budget_exhausted`). The worst-case extra delay before the provider is `TotalPreProviderBudget`, with or without a verifier. Storing a fresh answer after a miss adds at most `Timeouts.Admission` (100 ms), as in Observe. A custom replay factory runs on the caller's thread, and if it fails, its time before the provider fallback is not covered by the budget. The budget is paid once: `BeforeProviderAsync` does not wait again.
- **The verifier fails closed.** `IChatHitVerifier` (in `Interfaces/`, with `ChatHitVerifierBase`) is optional; the default is none. Reject, exception and timeout all turn the hit into a miss: the provider is called once and the outcome is `HitRejected` with a code (`verifier_rejected` or the verdict's own code cut to 64 characters, `verifier_timeout`, `verifier_error`). The call is run off the caller's stack and raced against the clock, so a verifier that ignores its token cannot hold the caller up. Timeout and error also count as a fallback at stage `verifier`. Caller cancellation still propagates. Known risk: a verifier that ignores its token keeps running on the thread pool after the timeout, and there is no cap on how many such calls are in flight. Verifier authors must honour the token; a cap on in-flight verifier calls is future work.
- **A hit the verifier rejected is not re-admitted.** (Since 2026-12-28 this holds [for exact hits only](#amendment-of-2026-12-28-more-than-one-match-and-a-refused-semantic-hit).) (A hit below `ServeSimilarityThreshold` is, since 2026-12-22: it is a neighbour that is too far away, so the fresh answer gets its own entry. An answer that lost its sources or is [too old](#amendment-of-2026-12-28-a-limit-on-the-age-of-a-served-answer) is replaced too.) The probe has no vector for an exact hit, and replacing a possibly good entry on one verifier decision is risky. A persistently rejected entry therefore costs one verifier call per request until it expires or the scope is invalidated.
- **Outcomes.** New kinds `ServedExact`, `ServedSemantic`, `HitRejected`. A real miss in Serve keeps the kind `WouldMiss`; the metric tag `semdis.mode=serve` tells it apart from Observe's hypothetical miss (the `would_` prefix is odd in Serve, and this is documented). The rejection code is a property of the outcome for observers and logs and is **never a metric tag**, because verifier codes are unbounded.
- **Admission in Serve.** A miss is admitted through the same path, with the tag `semdis:serve`. The mode guard changed from "skip unless Observe" to "skip if the mode flipped to Bypass", which is identical for existing Observe behaviour. Entries written earlier in Observe are served after you switch (a warm start).
- **Streaming.** A hit is replayed as chunked updates (`ReplayChunkChars`, 32 by default, never splitting a surrogate pair); the outcome is published before the first update. A miss streams from the provider and is admitted only after a clean end, so failed, cancelled, abandoned and truncated streams are never stored. `ObserveStreaming = false` still bypasses streaming in every mode; the option keeps its name so existing configuration keeps working.
- **Replay is a seam.** `IChatReplayFactory` builds the response and the updates; `ChatReplayFactory` is the default.
- **Not decided here.** `UnsetTemperature` stays `Bypass` ([ADR 0009](0009-unset-temperature-defaults-to-bypass.md) is still open), so a pipeline that never sets a temperature is never served.

## Amendment of 2026-12-28: a limit on the age of a served answer

`MaxServedAge` refuses a hit that was stored too long ago (`HitRejected`, `too_old`). The same request calls the provider, with its own token, and its answer is stored. For an exact hit it takes the place of the old entry; for a semantic hit it becomes an entry of its own. An entry that does not say when it was stored counts as too old (`age_unknown`).

**There is no background refresh**, which would serve the old answer and call the provider after the caller has left:

- The client below Semdis may read the current request, a token of the user or a scoped service. After the response these are gone or, in the worst case, belong to another request. Semdis cannot tell whether that client is safe to call.
- A served hit would then also spend tokens. That breaks "at most one provider call for each request, made for its caller", and rate limits and traces above Semdis would not see the call.
- It would need a deadline, a limit on parallel calls and shutdown handling of its own.

Only the application can know that its client is safe to call without a request. It can read `MatchedEntryAge` in an observer and refresh in a job of its own.

## Amendment of 2026-12-28: the tokens of an answer are saved with it

The middleware stores the input and output tokens that the provider reported (`CachedResponse.Usage`). A hit reports them as `ChatCacheOutcome.MatchedUsage`, and served hits add them to `semdis.chat.saved.tokens`. That is a counter of its own because `semdis.chat.tokens` counts what was spent.

**A served response still has no usage.** Middleware above Semdis would count the tokens as spent a second time.

## Amendment of 2026-12-28: more than one match, and a refused semantic hit

**The next best match may be served.** `MaxCandidates` (default 1, at most 8) says how many semantic matches one request may try. Each one passes the checks of the first: the serve threshold, an answer with its sources, its own age, and the verifier.

- **The default stays 1.** Each further match can cost a verifier call, and that is for the user to decide. The default makes the same store calls as before.
- **One deadline for all checks.** `Timeouts.Verifier` counts from the first check, so the longest delay is what it was. A timeout or an error ends the loop, so calls that hang cannot pile up.
- **The outcome tells about the best match** when none is served, because that is the one a threshold or a verifier has to be tuned for.

**The fresh answer is stored after a semantic hit was refused by a decision.** Before, only some refusals did that, and a question whose nearest neighbour the verifier always refused paid for a verifier call and a provider call on every repeat. The two reasons above against storing do not hold here: the probe has the vector, and the answer gets a key of its own, so it replaces nothing. For an exact hit both still hold, so it is replaced only when it is too old or lost its sources.

After a timeout or an error of the verifier about the best match nothing is stored: a broken verifier would otherwise fill the cache with near copies.

**One verifier is built in**, `NumberAndNegationVerifier`, and it is off until it is registered. It compares numbers and negation without a model call. Its word list is short on purpose: "second" and "one" are often not numbers, and each word that is wrong costs a good hit.

> **PLANNED - not built yet:** serving non-text or multi-message answers.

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
