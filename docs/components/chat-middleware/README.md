# Chat middleware (Semdis.Extensions.AI)

**What this is:** how the `IChatClient` middleware works: what it does for your chat traffic, what it deliberately does not do, the rules that decide whether a request is looked at, how requests are fingerprinted and scoped, and how it stays out of your way when something fails. Read it before you add `UseSemdis` to a pipeline, write a bypass rule or a scope resolver, or read the middleware's metrics. For the full step-by-step trace see the [code flow](../../code-flow/README.md) section.

Package: `src/Semdis.Extensions.AI/` (depends on `Semdis`, `Microsoft.Extensions.AI`). Entry types: `SemdisChatClient` (`src/Semdis.Extensions.AI/SemdisChatClient.cs`), `UseSemdis` (`src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs`) and `AddSemdisChat` (`src/Semdis.Extensions.AI/SemdisChatServiceCollectionExtensions.cs`).

## What it does today

`SemdisChatClient` is a `DelegatingChatClient`. In **Observe** mode (the default) it measures what a semantic cache **would** do for your live traffic, without ever changing an answer.

- The provider is called **exactly once** per request, with your own messages, options and cancellation token.
- The provider's response is returned as the **same instance**. Streaming updates are yielded untouched. Provider exceptions propagate unchanged and are never retried.
- Nothing from the cache is ever substituted into a response.
- For each request it publishes one *outcome*: would it have been an exact hit, a semantic hit, a miss, or was it bypassed. You read these as metrics, trace activities, logs, or in your own observer.
- After a successful provider call on a would-miss, it can store the fresh answer (see [Admission](#admission)). This is the only write it does, and it is why Observe warms the cache.

Why start with Observe: you can find out how much a semantic cache would save, on real traffic, before you trust it with a single answer.

## What it does not do (yet)

- It does not serve cached answers. `SemdisChatMode` has only `Bypass = 0` and `Observe = 1` (`src/Semdis.Extensions.AI/Options/SemdisChatMode.cs`).
- It does not replay cached answers as a stream.
- It does not retry, rewrite or reorder your messages or options.

> **PLANNED - not built yet:** **Serve mode** and **streaming replay**. The enum doc says Serve arrives later as an additive value, and `IChatModeHandler` (`src/Semdis.Extensions.AI/Interfaces/IChatModeHandler.cs`) is the seam where a serving handler would consume the same prepared request and probe result. Outcome kinds are an "open set" so served kinds can be added without breaking observers. Nothing here exists in code today.

## Modes: Observe vs Bypass

| Mode | What happens | Cost |
|---|---|---|
| `Observe` (default) | Full pipeline: eligibility, fingerprint, probe, provider call, admission, outcome. | Near-zero added latency in the default concurrent mode (see [probe](#the-probe-and-deadlines)). |
| `Bypass` | Transparent pass-through. One counter increment on `semdis.chat.requests` with reason `mode_bypass`. No cache, no embedder, no resolver, no activity, no log. | One counter tick. |

The mode is read per request, so changing `Mode` in configuration applies to the next request without a restart (`src/Semdis.Extensions.AI/SemdisChatClient.cs`, `src/Semdis.Extensions.AI/Runtime/BypassChatHandler.cs`, `src/Semdis.Extensions.AI/Runtime/ObserveChatHandler.cs`). Bypass is the "kill switch": use it when you want the middleware installed but silent.

## Setup

### With dependency injection

```csharp
services.AddSemdis(config.GetSection("Semdis")).AddCache("faq", c => c.UseEmbeddingGeneratorKey("embed"));
services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat
    .UseSingleTenantScope("public", "kb-1"));
services.AddChatClient(sp => innerClient)
    .UseOpenTelemetry()
    .UseSemdis("faq");
```

- `AddSemdisChat(cacheName, IConfiguration? semdisSection, Action<ISemdisChatBuilder>? configure)` is idempotent per cache name. It registers the options pipeline, a startup check and the default services. If the named cache does not exist, validation fails at startup (`src/Semdis.Extensions.AI/Registration/SemdisChatStartupValidator.cs`).
- `UseSemdis()` with no name uses the only registered cache, or the one named `default`. With several caches and none named `default` it throws when the pipeline is built, so pass a name.
- `UseSemdis(ISemdisCache cache, Action<ISemdisChatBuilder> configure)` is the no-DI path. Options are fixed when the pipeline is built (no reload), and `configure` is required because it must supply a scope resolver.
- `AddSemdisOutcomeObserver<T>()` registers an observer that applies to every Semdis chat client.

Check the exact overloads in `src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs`. The root `README.md` has a longer example. The sample project (`samples/Semdis.Sample`) does not use the chat middleware.

### Where it goes in the pipeline

Order matters: `UseOpenTelemetry`, then `UseSemdis`, then logging, then the provider. Place it:

- **after** any middleware that changes messages or options (for example one that sets temperature), so the cache sees the final request;
- **before** function invocation, because tool calls bypass;
- **not** next to `UseDistributedCache` (two caches on one request is confusing and double-counts).

### Configuration layers

Options are bound in this order, later wins (`src/Semdis.Extensions.AI/Options/SemdisChatOptionsConfigurer.cs`):

1. configuration section `Defaults:Chat`
2. configuration section `Caches:<cacheName>:Chat`
3. code: `Configure(Action<SemdisChatOptions>)` on the builder

A reload that fails validation is rejected, the last good options stay in force, and `semdis.chat.config.reload.failures` goes up. The first snapshot must be valid or the pipeline fails fast at build time. Mode and options reload live; *structural* parts (scope resolver, fingerprinter, rules, observers) are read once, so changing them needs a restart. See [configuration](../configuration/README.md) for the option reference.

## Eligibility: which requests are looked at

Caching a chat answer is only safe when the answer depends on nothing but the question text. Anything else (tools, history, hidden state, high randomness) could make a stored answer wrong for the next caller. So before any cache work, an *eligibility policy* decides whether the request may use the cache. If a rule matches, the request **bypasses**: the provider is called as normal and the outcome records the reason code.

![The 15 built-in bypass rules in the order they run](../../assets/images/components/chat-bypass-rule-order.svg)

*Figure 1. The built-in rules, numbered in the order they run.*

Rules run in a fixed order, cheapest first, and the **first match wins** (`src/Semdis.Extensions.AI/Eligibility/Rules/BuiltInChatBypassRules.cs`). Custom rules run after the built-ins, so they can only add bypasses, never remove one.

| # | Reason code | Bypasses when | Why it exists | Toggle |
|---|---|---|---|---|
| 1 | `streaming_disabled` | The request streams and `ObserveStreaming` is false | Lets you turn streaming observation off | `ObserveStreaming` option |
| 2 | `background_response`, `continuation_token` | Background responses are allowed, or a continuation token is present | The answer is not one complete response, so it cannot be stored as one | `Bypass.BackgroundResponses` |
| 3 | `conversation_id` | `ChatOptions.ConversationId` is set | The provider holds hidden server-side history | `Bypass.ConversationId` |
| 4 | `tools` | Tools are supplied, or `AllowMultipleToolCalls` is set | The answer may be a tool call, or depend on tools | `Bypass.Tools` |
| 5 | `tool_mode` | A tool mode other than none is set | Same reason as tools | `Bypass.Tools` |
| 6 | `unsupported_role` | A null message, or a role outside system, developer, user, assistant, tool | Unknown roles cannot be reasoned about | none |
| 7 | `multi_turn` | Any assistant or tool message, or the user-message count is not exactly 1 | The answer depends on history, not just one question | `Bypass.MultiTurn` |
| 8 | `non_text` | Any content that is not text | Images, files and the like are not part of the question key | `Bypass.NonTextContent` |
| 9 | `empty_question` | The question is blank | Nothing to look up | none |
| 10 | `question_too_long` | Question longer than `MaxQuestionChars` (4096) | Bounds embedding cost | none |
| 11 | `temperature` | Temperature above `MaxTemperature` (0.2), or NaN | A high-temperature answer is meant to vary, so reusing one is wrong | `Bypass.Temperature` |
| 12 | `temperature_unset` | Temperature is null and `UnsetTemperature` is `Bypass` (default) | The provider default may be high; see [open decision](#open-decision-unset-temperature) | `UnsetTemperature` option |
| 13 | `raw_representation` | `RawRepresentationFactory` or a raw representation is present, unless an adapter trusts it | Provider-specific data the fingerprint cannot see | `Bypass.RawRepresentation` |
| 14 | `unknown_properties` | An `AdditionalProperties` key that is not trusted | Unknown data might change the answer | `Bypass.UnknownAdditionalProperties` |
| 15 | `unknown_options` | A `ChatOptions` property this version does not know, with a non-default value | Forward safety: a newer Microsoft.Extensions.AI may add options that change the answer | none |

Other reason codes come from outside the rule list (`src/Semdis.Extensions.AI/Eligibility/BypassReason.cs`): `mode_bypass`, `provider_unknown`, `fingerprint_unavailable`, `scope_unresolved`, `scope_error`, `scope_timeout`, `eligibility_error`. A `BypassReason` is an open set (a record struct holding a code), but keep custom codes few: they become metric tag values.

Notes:

- Rule 15 uses reflection over `ChatOptions` and a fixed list of known names (`src/Semdis.Extensions.AI/Eligibility/ChatOptionsProperties.cs`).
- **Provider identity** is checked after the rules: the model id must be known, and the provider must be identifiable (from `ChatClientMetadata` or `ProviderIdentityOverride`), unless `AllowUnknownProvider` is true. Otherwise the request bypasses as `provider_unknown`. Why: two different providers must never share cache entries by accident.
- Turning a toggle off is allowed but logs warning `BypassToggleDisabled` (2003). The fingerprint then also covers the data the rule used to guard (tools, history, conversation state), so entries stay separate.
- To add your own rule, implement `IChatBypassRule` (`src/Semdis.Extensions.AI/Interfaces/IChatBypassRule.cs`) and register it with `AddBypassRule`. It must be synchronous and do no I/O. See [extending](../../extending/README.md).
- `ReplaceEligibilityPolicy` replaces the whole policy **including the safety rules**. It is for advanced use only. The abstract `ChatEligibilityPolicyBase` is the template to derive from.

## Fingerprinting (chatctx-v1)

The cache key for a chat request has two parts: the **question text** (what the engine matches, exactly or by meaning) and a **request fingerprint** (everything else that shapes the answer). The fingerprint becomes the `RequestContext` of the cache scope, so two requests with the same question but a different model, system prompt or temperature never share an entry.

- Format: `chatctx-v1:` followed by 64 lowercase hex characters (SHA-256). Type: `ChatFingerprint(int Version, string Value)` (`src/Semdis.Extensions.AI/Fingerprinting/ChatFingerprint.cs`).
- The default is `Sha256ChatRequestFingerprinter`, which writes fields to a length-prefixed canonical byte stream (`CanonicalWriter`) so no field can "shift" into its neighbour.
- Hashed, in order: a domain tag and version; provider (name or override); endpoint (normalised, no query, fragment or credentials); model id; instructions; system and developer messages; the user message author name; response format (including JSON schema, canonicalised); temperature, topP, topK, max output tokens, penalties, seed; stop sequences (sorted); tools; conversation state; `FingerprintSalt`; history (tools, conversation state and history are only reachable when the matching toggle is off); trusted additional properties; then contributors in name order.
- **Not** hashed, on purpose: the question (it is the key itself); tenant, authorization scope and knowledge revision (they are separate scope fields so a scope can be invalidated on its own); the embedding identity (already part of the bound cache scope).
- If a value cannot be written in a stable way (an unknown content type, NaN, an unpaired surrogate), no fingerprint is produced and the request bypasses as `fingerprint_unavailable`. Safe by default.
- The fingerprint is opaque and is never logged or used as a metric tag by default.

Use `FingerprintSalt` to separate entries when something outside the request changes the answer, such as a prompt-template version. To add data to the fingerprint, implement `IFingerprintContributor`. A provider adapter (`IChatProviderAdapter`) is a contributor that also tells the rules which provider-specific properties it trusts; the package ships no built-in adapters. The base class is `ChatRequestFingerprinterBase`. See [extending](../../extending/README.md).

## Scope resolution and multi-tenant isolation

A **scope** answers "who is asking, and which version of the knowledge applies". It has three parts:

| Part | Meaning |
|---|---|
| `TenantId` | Which tenant or customer |
| `AuthorizationScope` | The permission boundary (for example a role set or document-access group) |
| `KnowledgeRevision` | The version of the data answers are drawn from; change it to retire old answers |

The middleware cannot guess these, so **there is no default resolver**. `ISemdisChatScopeResolver` (`src/Semdis.Extensions.AI/Interfaces/ISemdisChatScopeResolver.cs`) returns a `ChatScopeResolution` (`src/Semdis.Extensions.AI/Scoping/ChatScopeResolution.cs`), either `Resolved(tenantId, authorizationScope, knowledgeRevision)` or `Unresolved(reason)`.

At pipeline build, the scope resolver is looked up in this order: an explicit builder call, a DI service keyed by cache name, an unkeyed DI service, and otherwise an `InvalidOperationException` that tells you to call `UseScopeResolver` or `UseSingleTenantScope`. Why fail instead of defaulting: a wrong guess would put one tenant's answers in front of another. Isolation is never silent.

- Multi-tenant apps: implement a resolver that reads tenant and permissions from your request context. It receives a `ChatRequestView` (a snapshot copy, so it cannot race with caller mutation).
- Single-tenant apps: `UseSingleTenantScope(authorizationScope, knowledgeRevision, tenantId = "default")` opts in explicitly (`SingleTenantScopeResolver`).
- If the resolver returns unresolved or a blank part, the request bypasses as `scope_unresolved`. If it throws, `scope_error`. If it is slow, `scope_timeout` (50 ms default).
- The probe also stamps the request fingerprint into the scope as `RequestContext`, then binds the scope to the embedder identity. Entries made with a different embedding model are therefore never matched.
- The probe reads the scope's version before any `await`. If the scope is invalidated while the provider call is running, admission is rejected (`rejected_stale_scope`) so a stale answer is never stored.

## The probe and deadlines

The *probe* is the cache-side work: scope, exact lookup, embedding, semantic lookup (`src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs`).

![The Observe-mode request lifecycle, numbered 1 to 5, with the four probe stages](../../assets/images/components/chat-observe-lifecycle.svg)

*Figure 2. Steps 1 to 5 match the list below.*

1. **Prepare** (synchronous, before any cache or provider work): build the request view, run eligibility, check provider identity, compute the fingerprint. A fault in any of these becomes a bypass.
2. **Start the probe.** By default (`ConcurrentProbe = true`) it begins with `Task.Yield()`, so the provider call starts first and the probe runs beside it. That is why Observe adds almost no latency. In sequential mode the probe runs first, up to `TotalPreProviderBudget`.
3. **Call the provider once**, with your data and token.
4. **Wait for the probe** (at most `MaxPostProviderWait` in concurrent mode), then run admission.
5. **Publish** the outcome (metrics, activity, log, observers) exactly once, and return the response.

Probe stages and default deadlines (`src/Semdis.Extensions.AI/Options/SemdisChatTimeouts.cs`):

| Stage | Default | Notes |
|---|---|---|
| Scope resolution | 50 ms | Can be pre-empted |
| Exact lookup | 25 ms | Synchronous in the engine, so a "detective" deadline: if it ran long the result is discarded |
| Embedding | 300 ms | Only after an exact miss, so exact repeats skip embedding |
| Semantic lookup | 50 ms | Detective deadline |
| Admission | 100 ms | Detective, and the store call is raced against it |
| `MaxPostProviderWait` | 100 ms | Concurrent mode only |
| `TotalPreProviderBudget` | 400 ms | Sequential mode only |

The validator requires each lookup timeout to be above zero, at most 30 seconds, and at most the pre-provider budget. A timeout never reaches the provider: the deadline token is separate from the caller's token.

A cache that does not implement the engine interface (`ISemdisCacheEngine`) runs in a degraded path: one combined deadline around a plain lookup, and admission embeds a second time. A warning (2015) is logged at startup.

## Admission

*Admission* decides whether the fresh provider answer is stored. It happens only for an eligible would-miss whose probe finished.

- A would-hit is never overwritten by the fresh response (`skipped_would_hit`).
- An incomplete probe, a probe fault, or a mode that changed to Bypass mid-request skips admission.
- `IChatAdmissionPolicy` then looks at facts about the response, never its text (`ChatAdmissionCandidate`: finish reason, non-text content, continuation token, background, text length, truncated, single assistant message). `DefaultChatAdmissionPolicy` rejects with a code: `finish_reason`, `finish_reason_missing` (when `RequireFinishReasonStop`, default true), `no_single_assistant_message`, `non_text`, `continuation_token`, `background`, `too_large` (over `MaxAdmitChars`, 16384, or truncated), `empty`.
- Stored entries carry `ExpectedScopeVersion`, an optional `EntryTimeToLive`, and the tag `semdis:observe`. Consider a dedicated cache name for Observe traffic, since it writes real entries.
- The base class is `ChatAdmissionPolicyBase` (fixed check order, each check overridable).

The result is an open-set enum, `ChatAdmissionResult`: `NotApplicable`, `Stored`, `Replaced`, `RejectedByPolicy`, `RejectedStaleScope`, `RejectedTooLarge`, `SkippedWouldHit`, `SkippedIncomplete`, `SkippedModeChanged`, `Failed`, `TimedOut`.

## Streaming

If a streaming request is ineligible, the middleware returns the inner stream itself, with no wrapper and no buffering. If it is eligible, a small iterator yields each update unchanged while a `StreamAccumulator` collects the text (capped by `MaxStreamBufferChars`, 16384). Admission runs only if the stream **ends cleanly**. If the consumer stops early, cancels or errors, the stream is abandoned and nothing is stored. The outcome is still emitted, with `ProviderResult = Abandoned`; its kind (one of `Bypassed`, `WouldHitExact`, `WouldHitSemantic`, `WouldMiss`, `CacheUnavailable`) comes from the probe, or is `CacheUnavailable` if the probe did not finish. There is no `Abandoned` outcome kind. Set `ObserveStreaming = false` to bypass all streaming.

## Observers and outcomes

Every request, including bypasses, failures and cancellations, produces one `ChatCacheOutcome` (`src/Semdis.Extensions.AI/Observation/ChatCacheOutcome.cs`). Its kind is one of `Bypassed`, `WouldHitExact`, `WouldHitSemantic`, `WouldMiss`, `CacheUnavailable` (an open set). It carries cache name, mode, bypass reason, match kind, similarity, matched entry id, admission result and code, provider result, fallback stage and reason, token counts, and three durations: overhead, probe and provider.

To receive outcomes, implement `ISemdisChatObserver.OnOutcome(in ChatCacheOutcome)` or derive from `SemdisChatObserverBase`, which routes by kind (`OnBypassed`, `OnWouldHit`, `OnWouldMiss`, `OnCacheUnavailable`, `OnOther`). Register with `AddSemdisOutcomeObserver<T>()` or `AddObserver` on the builder. Observers are called inline, so keep them fast.

The outcome intentionally has **no** tenant, scope, fingerprint or vector fields. The question is included only when `CaptureText` is on (see [telemetry](../telemetry/README.md)).

To estimate savings: count the `WouldHit*` outcomes and read `semdis.chat.tokens` with `semdis.outcome=would_hit`.

## Failure isolation

The rule is simple: **the cache is never the reason a request fails.**

| What goes wrong | What happens |
|---|---|
| Eligibility, fingerprint or resolver throws | Request bypasses; provider called normally |
| Scope, lookup, embedding or admission is slow or throws | Stage is abandoned, counted in `semdis.chat.fallbacks`, provider still gets your data |
| Probe is unfinished when the provider returns | Outcome is `CacheUnavailable`; nothing admitted |
| Store call blocks | Raced against the admission deadline; the response is not held up |
| Provider throws | Exception propagates unchanged; counted in `semdis.chat.provider.errors` |
| Caller cancels | Cancellation reaches the provider unchanged; nothing is admitted |
| An observer throws | Caught, counted in `semdis.chat.observer.errors`, warning 2011 (throttled), never reaches the caller |
| Metrics, activity or log code throws | Swallowed |
| Bad options on reload | Rejected, last good options kept |

`OutOfMemoryException` is never swallowed. Repeated warnings are throttled per key (`LogThrottle`, default 30 s). Sources: `src/Semdis.Extensions.AI/Runtime/ChatRuntime.Publish.cs`, `src/Semdis.Extensions.AI/Runtime/ObserveSession.cs`.

## Durable and agent frameworks

- Keep `UseSemdis` **inside** an activity or LLM-call step, never in replayed orchestrator code. Replay would re-run the cache side effects.
- Agent threads carry a conversation id or message history, so today they **bypass** (`conversation_id`, `multi_turn`, `tools`). Expect low hit rates for agent traffic until that changes.
- Observe writes real entries tagged `semdis:observe`, so use a dedicated cache name for experiments.

## Open decision: unset temperature

`UnsetTemperature` defaults to `Bypass`. A pipeline that never sets `ChatOptions.Temperature` therefore shows about 100% bypass, with reason `temperature_unset`. This is a known surprise, and whether to keep this default is **not decided** (the owner will choose).

Today you can: set a temperature in the pipeline (for example `ConfigureOptions(o => o.Temperature ??= 0.0f)` on the chat client builder), or opt in with `UnsetTemperature = Allow`. With `Allow` the fingerprint still separates an unset temperature from an explicit one. To diagnose, chart `semdis.chat.requests` by `semdis.bypass.reason`; if `temperature_unset` dominates, this is the cause.

## Key types

| Area | Types | Source |
|---|---|---|
| Client | `SemdisChatClient`, `SemdisChatBuilder`, `SemdisChatDependencies` | `src/Semdis.Extensions.AI/` |
| Runtime | `ChatRuntime`, `ObserveChatHandler`, `ObserveSession`, `ChatProbeRunner`, `Deadline` | `src/Semdis.Extensions.AI/Runtime/` |
| Eligibility | `DefaultChatEligibilityPolicy`, `BuiltInChatBypassRules`, `ChatRequestView` | `src/Semdis.Extensions.AI/Eligibility/` |
| Fingerprint | `Sha256ChatRequestFingerprinter`, `CanonicalWriter` | `src/Semdis.Extensions.AI/Fingerprinting/` |
| Scope | `ChatScopeResolution`, `SingleTenantScopeResolver` | `src/Semdis.Extensions.AI/Scoping/` |
| Admission | `DefaultChatAdmissionPolicy`, `ChatAdmissionCandidate` | `src/Semdis.Extensions.AI/Admission/` |
| Observation | `ChatCacheOutcome`, `ChatOutcomeKind`, `SemdisChatObserverBase` | `src/Semdis.Extensions.AI/Observation/` |
| Contracts | 21 interfaces | `src/Semdis.Extensions.AI/Interfaces/` |
| Constants | `ChatConstants` (all defaults and names) | `src/Semdis.Extensions.AI/Constants/ChatConstants.cs` |

## Related

- [Telemetry](../telemetry/README.md): metrics, activities, log events and privacy options
- [Configuration](../configuration/README.md): the full options reference
- [Hosting and DI](../hosting-and-di/README.md): `AddSemdis`, cache registration
- [Cache engine](../cache-engine/README.md): the store the probe talks to
- [Code flow](../../code-flow/README.md): the request path in detail
- [Extending](../../extending/README.md): writing rules, contributors, admission policies, observers
- [Decisions](../../decisions/README.md)
- [Overview](../../overview/README.md)
