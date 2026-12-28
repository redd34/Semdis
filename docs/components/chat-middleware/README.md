# Chat middleware (Semdis.Extensions.AI)

**What this is:** how the `IChatClient` middleware works: what it does for your chat traffic, what it deliberately does not do, the rules that decide whether a request is looked at, how requests are fingerprinted and scoped, and how it stays out of your way when something fails. Read it before you add `UseSemdis` to a pipeline, write a bypass rule or a scope resolver, or read the middleware's metrics. For the full step-by-step trace see the [code flow](../../code-flow/README.md) section.

Package: `src/Semdis.Extensions.AI/` (depends on `Semdis`, `Microsoft.Extensions.AI`). Entry types: `SemdisChatClient` (`src/Semdis.Extensions.AI/SemdisChatClient.cs`), `UseSemdis` (`src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs`) and `AddSemdisChat` (`src/Semdis.Extensions.AI/SemdisChatServiceCollectionExtensions.cs`).

## What it does today

`SemdisChatClient` is a `DelegatingChatClient` with three modes: **Bypass**, **Observe** (the default) and **Serve** (you opt in). In **Observe** mode it measures what a semantic cache **would** do for your live traffic, without ever changing an answer.

- The provider is called **exactly once** per request, with your own messages, options and cancellation token.
- The provider's response is returned as the **same instance**. Streaming updates are yielded untouched. Provider exceptions propagate unchanged and are never retried.
- Nothing from the cache is ever substituted into a response.
- For each request it publishes one *outcome*: would it have been an exact hit, a semantic hit, a miss, or was it bypassed. You read these as metrics, trace activities, logs, or in your own observer.
- After a successful provider call on a would-miss, it can store the fresh answer (see [Admission](#admission)). This is the only write it does, and it is why Observe warms the cache.

Why start with Observe: you can find out how much a semantic cache would save, on real traffic, before you trust it with a single answer. When the numbers convince you, switch a cache to [Serve mode](#serve-mode).

## What it does not do (yet)

- In Observe and Bypass it never serves a cached answer. Only `Serve` does, and only when you set it (`src/Semdis.Extensions.AI/Options/SemdisChatMode.cs`).
- It does not share provider calls. Identical requests that miss at the same moment each call the provider, also when the cache has [`ShareConcurrentMisses`](../hosting-and-di/README.md#sharing-concurrent-misses) on ([ADR 0024](../../decisions/0024-shared-misses-belong-to-all-their-callers.md)).
- It does not retry, rewrite or reorder your messages or options.
- It does not put token usage, model id or reasoning on a served answer. What the hit saved is [on the outcome](#how-many-tokens-a-hit-saved). A served answer is text, with its citations when the cache saves sources (see [what is rebuilt](#what-a-served-response-contains)).

> **PLANNED - not built yet:** serving non-text or multi-message answers.

## Modes: Bypass, Observe and Serve

| Mode | What happens | Cost |
|---|---|---|
| `Observe` (default) | Full pipeline: eligibility, fingerprint, probe, provider call, admission, outcome. | Near-zero added latency in the default concurrent mode (see [probe](#the-probe-and-deadlines)). |
| `Serve` (opt in) | Observe's pipeline plus a cache answer: a hit is returned and the provider is **not** called. Everything else calls the provider exactly once, like Observe. See [Serve mode](#serve-mode). | Up to `TotalPreProviderBudget` (400 ms) before the provider, because the probe runs first. |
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

Check the exact overloads in `src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs`. The root `README.md` has a longer example. To see a cached chat answer without an API key, run `dotnet run --project samples/Semdis.Sample`: it asks a made-up model the same question twice, in other words, in Serve mode.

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
| 15 | `unknown_options` | A `ChatOptions` property this version does not know, with a non-default value, unless an adapter vouches for it | Forward safety: a newer Microsoft.Extensions.AI may add options that change the answer | none |

Other reason codes come from outside the rule list (`src/Semdis.Extensions.AI/Eligibility/BypassReason.cs`): `mode_bypass`, `question_not_selected`, `provider_unknown`, `fingerprint_unavailable`, `scope_unresolved`, `scope_error`, `scope_timeout`, `eligibility_error`. A `BypassReason` is an open set (a record struct holding a code), but keep custom codes few: they become metric tag values.

Notes:

- Rule 15 uses reflection over `ChatOptions` and a fixed list of known names (`src/Semdis.Extensions.AI/Eligibility/ChatOptionsProperties.cs`). An `IChatProviderAdapter` can vouch for a property by name with `TrustsOptionsProperty` (default `false`). It must then write into the fingerprint everything about the value that can change the answer. When the rule first matches, warning `NothingCached` (2017) names the options type and the properties, never their values.
- **Provider identity** is checked after the rules: the model id must be known, and the provider must be identifiable (from `ChatClientMetadata` or `ProviderIdentityOverride`), unless `AllowUnknownProvider` is true. Otherwise the request bypasses as `provider_unknown`. Why: two different providers must never share cache entries by accident.
- Turning a toggle off is allowed but logs warning `BypassToggleDisabled` (2003). The fingerprint then also covers the data the rule used to guard (tools, history, conversation state), so entries stay separate.
- To add your own rule, implement `IChatBypassRule` (`src/Semdis.Extensions.AI/Interfaces/IChatBypassRule.cs`) and register it with `AddBypassRule`. It must be synchronous and do no I/O. See [extending](../../extending/README.md).
- `ReplaceEligibilityPolicy` replaces the whole policy **including the safety rules**. It is for advanced use only. The abstract `ChatEligibilityPolicyBase` is the template to derive from.

With a [question selector](#context-in-the-user-message-select-the-question), rules 9 and 10 and the limit below look at the selected question only.

A question longer than `MaxSemanticQuestionChars` (512) is not bypassed, but it only hits on an exact match. In a long prompt the shared text outweighs the question in the vector: with 1,000 characters of the same context in front, all pairs of ten different questions scored 0.90 or more with both all-MiniLM-L6-v2 and bge-small-en-v1.5. **Put retrieved context in a system message or in the instructions, not in the user message**: there it is part of the fingerprint, so only the question is compared. If it must stay in the user message, [select the question](#context-in-the-user-message-select-the-question). The limit is a safety net, not a cure: with bge-small, 100 characters of shared context were enough to push 58% of the pairs to 0.90.

## Context in the user message: select the question

Many prompt templates put retrieved text and the question into one user message. Tell the middleware where the question is:

```csharp
const string Marker = "Question: ";

chat.UseQuestionSelector(text =>
{
    int at = text.IndexOf(Marker, StringComparison.Ordinal);
    bool clear = at >= 0 && at == text.LastIndexOf(Marker, StringComparison.Ordinal);
    return clear ? (at + Marker.Length).. : null; // a user or a document may have written the marker too: do not guess
});
```

Only that part is embedded, compared and stored as the question. **All text before and after it becomes part of the scope**, so an answer is never served for another context, not even one that differs by a space or is split into other message parts. The provider still gets the whole message.

| The function returns | What happens |
|---|---|
| A range | That part is the question |
| `Range.All` | The whole message is the question. Use it for messages your application sends without context |
| `null` | It cannot tell where the question is: the request bypasses as `question_not_selected`, and warning 2017 says so once |
| A range outside the text, or it throws | The request bypasses as `eligibility_error` |
| An empty or blank part | The request bypasses as `empty_question` |

- A bypass rule that applies to the request anyway, such as `multi_turn`, is reported instead of `question_not_selected` or `eligibility_error`. For a message over `MaxQuestionChars`, only the rules before the length rule (1 to 9) are.
- A question that is itself split over several message parts is only matched as written, never by meaning.
- The function gets the text of the last user message, joined when it has several text parts. It runs on your thread for every request, so keep it fast and thread-safe.
- **The place matters.** The selected text is matched like any question: by meaning, or as the same text, where extra spaces on one line do not count. Context left inside it brings the wrong matches back, and a selection that starts in the middle of the question compares only the rest of it. Use a marker that only your application writes, and return `null` when it is not clear.
- **Expect hits only when the same context comes back.** If a reworded question makes your retriever return other passages, it is a miss.
- Each distinct context is its own scope. Set a time to live so that old **entries** can be removed. It does not bound everything: PostgreSQL also keeps one small **version row** for every scope ever written, and neither expiry nor compaction deletes it. If most requests bring a new context, that table keeps growing. Watch its size, and see [how versions are kept and pruned](../../extending/storage-providers.md#how-it-maps-the-contract).
- The resolver, bypass rules, contributors, verifier and `CaptureText` see the selected part as `Question`. `ChatRequestView.Messages` still holds the whole text. When no question was selected, `CaptureText` records no question, but your own bypass rules still see the whole message as `Question`. Do not put message text in an exception your function throws: `CaptureFailureDetail` can log it.
- Setting a selector for the first time starts the cache cold: older entries hold whole prompts and are never matched again.

Without a selector the middleware cannot know that a message holds more than a question, so shared text under 512 characters can still cause wrong matches. See [ADR 0020](../../decisions/0020-the-application-selects-the-question.md).

## An adapter for Semantic Kernel

When a Semantic Kernel call carries a `Kernel` (`InvokePromptAsync`, `ChatCompletionAgent`, `GetChatMessageContentAsync(history, settings, kernel)`), Semantic Kernel passes `KernelChatOptions`, a subclass of `ChatOptions` with properties Semdis does not know. So those calls bypass as `unknown_options`. The subclass is internal to Semantic Kernel, so the adapter finds it by name and reads it with reflection; if a later version renames something, the calls bypass again. An adapter in your application can vouch for them. Semdis has no Semantic Kernel dependency and ships no such adapter, so copy this one and check it against your version (it was run with Semantic Kernel 1.83.0):

```csharp
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;

public sealed class SemanticKernelAdapter : IChatProviderAdapter
{
    public string Name => "semantic-kernel";

    public bool AppliesTo(ChatClientMetadata? metadata) => true;

    public bool TrustsAdditionalProperty(string key) => false;

    public bool TrustsRawRepresentationFactory(ChatOptions options) => false;

    // Everything not named here, ChatMessageContent included, still bypasses.
    public bool TrustsOptionsProperty(ChatOptions options, string propertyName) =>
        IsKernelOptions(options) && propertyName switch
        {
            // The kernel reaches the model only through function calling, which CanWrite refuses.
            "Kernel" => true,
            "ExecutionSettings" => CanWrite(SettingsOf(options)),
            _ => false,
        };

    public void Contribute(ChatRequestView request, IFingerprintWriter writer)
    {
        if (request.Options is { } options && IsKernelOptions(options) && SettingsOf(options) is { } settings && CanWrite(settings))
        {
            var data = settings.ExtensionData?.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray();
            writer.WriteString("execution_settings", JsonSerializer.Serialize(new object?[] { settings.ServiceId, settings.ModelId, data }));
        }
    }

    private static bool IsKernelOptions(ChatOptions options) =>
        options.GetType().FullName == "Microsoft.Extensions.AI.KernelChatOptions";

    private static PromptExecutionSettings? SettingsOf(ChatOptions options) =>
        options.GetType().GetProperty("ExecutionSettings")?.GetValue(options) as PromptExecutionSettings;

    // Only settings that can be written in full: the base type, no function calling, and plain values.
    // Semantic Kernel passes the base type here, with a subclass's members as extension data.
    private static bool CanWrite(PromptExecutionSettings? settings) =>
        settings is not null
        && settings.GetType() == typeof(PromptExecutionSettings)
        && settings.FunctionChoiceBehavior is null
        && (settings.ExtensionData?.Values.All(value => value is null or string or bool or int or long or float or double or decimal or JsonElement or IEnumerable<string>) ?? true);
}
```

```csharp
services.AddChatClient(innerClient).UseSemdis("faq", chat => chat.AddProviderAdapter(new SemanticKernelAdapter()));
```

What still bypasses with it: function calling, a set `ChatMessageContent`, setting values that are not plain, and any setting that Semantic Kernel passes on as an additional property (`unknown_properties`), which includes the extra members of a connector's own settings class. Options Semdis itself does not know bypass too. Set a temperature in the execution settings, or the request bypasses as `temperature_unset`.

The adapter assumes that nothing between Semdis and the model reads the `Kernel` to change the request. If your own `IChatClient` middleware does (for example it adds tenant data from `Kernel.Data` to the messages), do not vouch for `Kernel`, or move that middleware above Semdis.

## Fingerprinting (chatctx-v2)

The cache key for a chat request has two parts: the **question text** (what the engine matches, exactly or by meaning) and a **request fingerprint** (everything else that shapes the answer). The fingerprint becomes the `RequestContext` of the cache scope, so two requests with the same question but a different model, system prompt or temperature never share an entry.

- Format: `chatctx-v2:` followed by 64 lowercase hex characters (SHA-256). Type: `ChatFingerprint(int Version, string Value)` (`src/Semdis.Extensions.AI/Fingerprinting/ChatFingerprint.cs`).
- The default is `Sha256ChatRequestFingerprinter`, which writes fields to a length-prefixed canonical byte stream (`CanonicalWriter`) so no field can "shift" into its neighbour.
- Hashed, in order: a domain tag and version; provider (name or override); endpoint (normalised, no query, fragment or credentials); model id; instructions; system and developer messages (with their position when one comes after another message, so `[system, user]` and `[user, system]` differ); the user message author name; response format (including JSON schema, canonicalised); temperature, topP, topK, max output tokens, penalties, seed; stop sequences (sorted); tools; conversation state; reasoning effort and output, when `ChatOptions.Reasoning` is set; `FingerprintSalt`; history (tools, conversation state and history are only reachable when the matching toggle is off); trusted additional properties; then contributors in name order.
- With a [question selector](#context-in-the-user-message-select-the-question), `:around:` and a second SHA-256 follow, over the text before and after the question and the place where each message part starts. When the question itself is split over parts, its exact text is in this hash too, so every such question has a scope of its own. The middleware adds it itself, so it also holds with your own fingerprinter.
- **Not** hashed, on purpose: the question (it is the key itself, apart from the split question above); tenant, authorization scope and knowledge revision (they are separate scope fields); the embedding identity (already part of the bound cache scope).
- If a value cannot be written in a stable way (an unknown content type, a hosted tool such as web search or an MCP server when `Bypass.Tools` is off, a reasoning setting this version does not know, NaN, an unpaired surrogate), no fingerprint is produced and the request bypasses as `fingerprint_unavailable`. Safe by default.
- The fingerprint is opaque and is never logged or used as a metric tag by default.
- Your application cannot rebuild the scope of a chat entry, because it does not know the fingerprint. So `RemoveByTagAsync` and `InvalidateScopeAsync` do not reach chat entries. See [removing a cached answer](#removing-a-cached-answer). `RemoveTenantAsync` does reach them.

Use `FingerprintSalt` to separate entries when something outside the request changes the answer, such as a prompt-template version. To add data to the fingerprint, implement `IFingerprintContributor`. A provider adapter (`IChatProviderAdapter`) is a contributor that also tells the rules which provider-specific properties it trusts; the package ships no built-in adapters (see [an adapter for Semantic Kernel](#an-adapter-for-semantic-kernel)). The base class is `ChatRequestFingerprinterBase`. See [extending](../../extending/README.md).

## Scope resolution and multi-tenant isolation

A **scope** answers "who is asking, and which version of the knowledge applies". It has three parts:

| Part | Meaning |
|---|---|
| `TenantId` | Which tenant or customer |
| `AuthorizationScope` | The permission boundary (for example a role set or document-access group) |
| `KnowledgeRevision` | The version of the data answers are drawn from; change it to retire old answers |

The middleware cannot guess these, so **there is no default resolver**. `ISemdisChatScopeResolver` (`src/Semdis.Extensions.AI/Interfaces/ISemdisChatScopeResolver.cs`) returns a `ChatScopeResolution` (`src/Semdis.Extensions.AI/Scoping/ChatScopeResolution.cs`), either `Resolved(tenantId, authorizationScope, knowledgeRevision)` or `Unresolved(reason)`.

At pipeline build, the scope resolver is looked up in this order: an explicit builder call, a DI service keyed by cache name, an unkeyed DI service, and otherwise an `InvalidOperationException` that tells you to call `UseScopeResolver` or `UseSingleTenantScope`. Why fail instead of defaulting: a wrong guess would put one tenant's answers in front of another. Isolation is never silent.

**Resolver lifetime.** A client built from the root provider (a singleton, which is what `AddChatClient` registers by default) takes the resolver from a new service scope for every request, so a scoped or transient resolver never keeps an earlier request's tenant. That new scope is not the web request's own scope: read the tenant from `IHttpContextAccessor` or another ambient source inside `ResolveAsync`, not from a scoped object your middleware filled in. A client built inside a service scope uses that scope's resolver. This detection works with Microsoft's container; with another container, register the resolver as a singleton. If your own provider wraps the root provider and adds or replaces a resolver, that one is not seen: pass it to `UseScopeResolver`. When a provider reports a resolver under the cache name but does not support keyed services, building the client fails. A provider of your own must implement `IKeyedServiceProvider` when you use `AddSemdisChat`: its setup is a keyed service, and building the client fails without it. A resolver that keeps state (a cache, say) must be registered as a singleton too, or passed as an instance.

The [hit verifier](#the-hit-verifier) has rules of its own. Every other part (bypass rules, contributors, adapters, policies, observers) is taken **once**, when the client is built: register those as singletons, and read the current user or tenant inside the call, never in the constructor.

- Multi-tenant apps: implement a resolver that reads tenant and permissions from your request context. It receives a `ChatRequestView` (a snapshot copy, so it cannot race with caller mutation).
- Single-tenant apps: `UseSingleTenantScope(authorizationScope, knowledgeRevision, tenantId = "default")` opts in explicitly (`SingleTenantScopeResolver`).
- If the resolver returns unresolved or a blank part, the request bypasses as `scope_unresolved`. If it throws, `scope_error`. If it is slow, `scope_timeout` (50 ms default).
- The probe also stamps the request fingerprint into the scope as `RequestContext`, then binds the scope to the embedder identity. Entries made with a different embedding model are therefore never matched.
- The probe reads the scope's version inside the exact stage, before the exact lookup and under the same `ExactLookup` deadline. If the scope is invalidated after that read, while the provider call is running, admission is rejected (`rejected_stale_scope`) so a stale answer is never stored.

## The probe and deadlines

The *probe* is the cache-side work: scope, exact lookup, embedding, semantic lookup (`src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs`).

![The Observe-mode request lifecycle, numbered 1 to 5, with the four probe stages](../../assets/images/components/chat-observe-lifecycle.svg)

*Figure 2. Steps 1 to 5 match the list below.*

1. **Prepare** (synchronous, before any cache or provider work): build the request view, run eligibility, check provider identity, compute the fingerprint. A fault in any of these becomes a bypass.
2. **Start the probe.** It always runs on the thread pool, never on your thread, so a store, embedder or scope resolver that blocks cannot hold your call. By default (`ConcurrentProbe = true`) the provider call starts at once and the probe runs beside it. That is why Observe adds almost no latency. In sequential mode the provider waits for the probe, up to `TotalPreProviderBudget` counted from the start of the request; a probe that finishes later is not used.
3. **Call the provider once**, with your data and token.
4. **Wait for the probe** (at most `MaxPostProviderWait` in concurrent mode), then run admission.
5. **Publish** the outcome (metrics, activity, log, observers) exactly once, and return the response.

Probe stages and default deadlines (`src/Semdis.Extensions.AI/Options/SemdisChatTimeouts.cs`):

| Stage | Default | Notes |
|---|---|---|
| Scope resolution | 50 ms | The resolver gets a token that is cancelled at the deadline |
| Exact lookup | 25 ms | Reads the scope version, then looks up the question, both under this one deadline. With a database store that is two round trips, so it usually needs raising |
| Embedding | 300 ms, or 5 s in Observe | Only after an exact miss, so exact repeats skip embedding. In Observe with the concurrent probe the limit is `ObserveEmbedding`: see below |
| Semantic lookup | 50 ms | Store stage, like the exact lookup |
| Admission | 100 ms | Runs off your thread and is raced against the deadline. The write gets its own token, not linked to yours |
| `MaxPostProviderWait` | 100 ms | Concurrent mode only |
| `TotalPreProviderBudget` | 400 ms | Sequential and Serve modes. Counted from the start of the request, so it bounds every stage before the provider |

**A slow embedder in Observe.** With the concurrent probe nobody waits for the embedding while the provider is running, so it may take up to `ObserveEmbedding` (5 seconds). The probe still ends `MaxPostProviderWait` after the provider has answered. If your embedder is often slower than your model, the outcome is `CacheUnavailable` with fallback stage `probe`: raise `MaxPostProviderWait`, which your callers then wait for. To give Observe the short deadline too, set `ObserveEmbedding` to the value of `Embedding`. Serve always uses `Embedding`, so raise that one and `TotalPreProviderBudget` before you switch a cache with a slow embedder to Serve.

The validator requires each lookup timeout to be above zero, at most 30 seconds, and at most the pre-provider budget. A timeout never reaches the provider: the deadline token is separate from the caller's token.

In an outage every request pays the deadline of the stage that fails. [`AddCircuitBreaker()`](../hosting-and-di/README.md#circuit-breakers) limits that to the first few requests. After those the stage fails at once, with fallback reason `error`, and the provider is called as usual. One case is different: in Observe, an embedder that hangs while a fast model answers may never open its circuit, and each request then waits up to `MaxPostProviderWait`. The linked section says what to change.

The store stages (exact lookup, semantic lookup, admission) give the store a token that is cancelled at the stage deadline. A store call that goes asynchronous is raced against the deadline, so the stage ends on time even if the store ignores the token; the token is released only when the call ends, and a late fault is observed. A store call that completes synchronously, like the in-memory store's, cannot be cut short: a store that blocks its thread is bounded by the probe-level wait (`TotalPreProviderBudget` or `MaxPostProviderWait`), not per stage. A lookup that completes after its deadline is counted as a timeout, logged (event 2008) and its result discarded. A failed scope version read is a cache failure of the exact stage (`CacheUnavailable`, stage `exact`, reason `error`), not a scope failure.

A cache that does not implement the engine interface (`ISemdisCacheEngine`) runs in a degraded path: one combined deadline (the sum of the exact, embedding and semantic deadlines) around a plain lookup, raced like a store stage, and admission embeds a second time. A warning (2015) is logged at startup.

## Admission

*Admission* decides whether the fresh provider answer is stored. It happens only for an eligible would-miss whose probe finished.

- A would-hit is never overwritten by the fresh response (`skipped_would_hit`).
- In Serve mode a *semantic* hit that was refused does not count as a would-hit, whoever refused it: the fresh answer is stored under the new question. An *exact* hit is replaced only when it was too old or without its sources. One that the [hit verifier](#the-hit-verifier) refused stays (see [ADR 0012](../../decisions/0012-serve-mode.md#amendment-of-2026-12-28-more-than-one-match-and-a-refused-semantic-hit)).
- An incomplete probe, a probe fault, or a mode that changed to Bypass mid-request skips admission. So does a hit verifier that was too slow or failed for the closest match, because then nothing was decided about it.
- `IChatAdmissionPolicy` then looks at facts about the response, never its text (`ChatAdmissionCandidate`: finish reason, non-text content, continuation token, background, text length, truncated, single assistant message). `DefaultChatAdmissionPolicy` rejects with a code: `finish_reason`, `finish_reason_missing` (when `RequireFinishReasonStop`, default true), `no_single_assistant_message`, `non_text` (including text with citations when the cache saves no sources, because a replay would lose them), `unsupported_citation` (the cache saves sources, but an annotation cannot be saved as one; see [citations and sources](#citations-and-sources)), `continuation_token`, `conversation_id` (the provider keeps the history under an id a cached answer cannot replace), `background`, `too_large` (over `MaxAdmitChars`, 16384, or truncated), `empty`.
- Stored entries carry `ExpectedScopeVersion`, an optional `EntryTimeToLive`, and the tag `semdis:observe` (or `semdis:serve` when the entry was written in Serve mode). Consider a dedicated cache name for Observe traffic, since it writes real entries.
- The base class is `ChatAdmissionPolicyBase` (fixed check order, each check overridable).
- The cache can still refuse: over a limit (`RejectedTooLarge`) or by its source policy (`RejectedByPolicy`). `AdmissionCode` then has the reason.

The result is an open-set enum, `ChatAdmissionResult`: `NotApplicable`, `Stored`, `Replaced`, `RejectedByPolicy`, `RejectedStaleScope`, `RejectedTooLarge`, `SkippedWouldHit`, `SkippedIncomplete`, `SkippedModeChanged`, `Failed`, `TimedOut`.

### Citations and sources

An answer with citations is cached only when the cache saves sources ([`Sources:Save`](../configuration/README.md#semdissourceoptions-sources)), and then with all of them or not at all ([ADR 0026](../../decisions/0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md)). `UseSourceProvider` on the chat builder adds the documents that your application put into the prompt. It runs after the admission policy accepted the answer, in the async flow in which the request started, and shares `Timeouts.Admission` with the write; if it fails or is too slow, the answer is not stored (`Failed` or `TimedOut`). It is not called when the cache saves no sources. Examples, and what to do when a document changes, are in the [guide](../../guides/source-caching.md).

## Streaming

If a streaming request is ineligible, the middleware returns the inner stream itself, with no wrapper and no buffering. If it is eligible, a small iterator yields each update unchanged while a `StreamAccumulator` collects the text (capped by `MaxStreamBufferChars`, 16384). Admission runs only if the stream **ends cleanly**. If the consumer stops early, cancels or errors, the stream is abandoned and nothing is stored. The outcome is still emitted, with `ProviderResult = Abandoned`; its kind (one of `Bypassed`, `WouldHitExact`, `WouldHitSemantic`, `WouldMiss`, `CacheUnavailable`) comes from the probe, or is `CacheUnavailable` if the probe did not finish. There is no `Abandoned` outcome kind. Set `ObserveStreaming = false` to bypass all streaming. In Serve mode a cached answer is replayed as a stream instead, and a miss is streamed from the provider and admitted only after a clean end (see [streaming in Serve mode](#streaming-in-serve-mode)).

## Serve mode

Before you enable Serve, check these. Semdis enforces the boundary you give it, but you choose the boundary.

- **The authorization scope must separate every audience that may get a different answer.** Entries are keyed by tenant, authorization scope, knowledge revision and the request fingerprint. There is no user dimension. Data that differs per user needs a per-user `AuthorizationScope`, or those requests must bypass.
- **Answers are cached per question text.** "What is my balance?" answered for one user is a hit for the next user in the same scope. Do not serve personal or stateful questions.
- **Add a check before serving.** Register a [hit verifier](#the-hit-verifier), and set `ServeSimilarityThreshold` higher than the cache's `SimilarityThreshold`. That threshold was tuned to measure would-be hits in Observe, not to answer users.
- **Refusals are cached too.** A refusal ("I can't help with that") that finishes with `Stop` is admitted and served like any other answer.
- **Context in the user message makes different questions match.** Put it in a system message, or [select the question](#context-in-the-user-message-select-the-question).
- **Long questions can collide.** An embedding model reads a limited number of tokens. Two questions longer than that window that share their start can get the same vector and match.

Serve mode is the step after Observe. **Opt in per cache** (`Mode = Serve`) only after you have read the Observe numbers and are happy with the hit rate and the match quality. A cached answer is now something your users read, so a wrong or stale entry is visible.

![The Serve request path: probe, hit check, optional verifier, replay or provider](../../assets/images/code-flow/chat-serve-request.svg)

*Figure 3. The Serve path. The full numbered trace is in [code flow](../../code-flow/README.md#11-chat-middleware-serve-mode).*

What happens for one request (`src/Semdis.Extensions.AI/Runtime/ServeChatHandler.cs`):

1. **Prepare and probe**, exactly as in Observe. The probe always runs *before* the provider in Serve (the setting `ConcurrentProbe` is ignored), because the answer is needed first.
2. **Wait for the probe**, at most `TotalPreProviderBudget` (400 ms default) counted from the start of the request. The probe runs on the thread pool, so this holds even when a store, embedder or scope resolver blocks its thread. If it times out (or finishes after the budget), fails or the request is ineligible, go to step 6.
3. **Hit check.** If the probe found an exact or semantic hit, take the cached answer from the matched entry. A miss goes to step 6. A semantic hit below `ServeSimilarityThreshold` (when set) is not served: the outcome is `HitRejected` with code `below_serve_threshold`, the verifier is not called, and it goes to step 6. The fresh answer is then stored, so the same question is an exact hit next time. Exact hits are not affected. A hit older than `MaxServedAge` (when set) is refused in the same way: see [the age of a served answer](#the-age-of-a-served-answer).
4. **Verify (optional).** If you registered a [hit verifier](#the-hit-verifier), it decides. Accept goes on. Reject, an exception or a timeout all mean "not served", go to step 6. With [`MaxCandidates`](#more-than-one-match) above 1, a match that step 3 or the verifier refused is followed by the next best one, which goes through both steps. After an exception or a timeout no other match is tried.
5. **Serve.** Build a response from the cached text and return it. The provider is not called. Outcome: `ServedExact` or `ServedSemantic`.
6. **Fall through to Observe.** Call the provider exactly once with your data and token, return its response unchanged, and admit the answer like Observe does (tag `semdis:serve`). Outcome: `WouldMiss` (a real miss; the `semdis.mode=serve` tag tells it apart from Observe's hypothetical one), `CacheUnavailable`, `Bypassed` or `HitRejected`.

`ServeChatHandler` derives from `ObserveChatHandler` and only adds step 2 to 5. The provider call, admission, stream capture and failure handling are inherited, so the tests that guard "the provider is called exactly once" in Observe guard Serve too.

**Failure isolation.** The wait for the probe and the verifier share one budget, `TotalPreProviderBudget`. A cache problem therefore never delays the provider call by more than that budget, and never fails the call. Storing the fresh answer after a miss adds at most `Timeouts.Admission` (100 ms), as in Observe. A custom replay factory runs on your thread, and if it fails, its time before the provider fallback is not covered by the budget. Only your own cancellation token still cancels the request, as in Observe.

### What a served response contains

Observe stores only the answer text and, when the cache saves sources, its [citations](#citations-and-sources), and only from a single assistant message with finish reason `Stop`, no tool calls, no continuation token. That is enough to rebuild a faithful answer. A served `ChatResponse` has:

- one assistant `ChatMessage` with the cached text, and finish reason `Stop`. Each saved source is a `CitationAnnotation` on that text, with the parts that `Sources:Save` keeps;
- **no** usage, model id, response id or timestamp. They would mislead observability middleware above Semdis, which would count the tokens as spent again (it reports zero tokens for served calls). What the hit saved is [on the outcome](#how-many-tokens-a-hit-saved);
- two markers in `ChatResponse.AdditionalProperties`: `semdis.served = true` and `semdis.served.match = "exact"` or `"semantic"`. The similarity is not exposed to the caller; observers get it.

Not kept by design: reasoning content, per-message author names and the raw provider representation. A request that asks for a reasoning summary or the full reasoning (`ReasoningOptions.Output`) is cached too, and its served answer has none. If your application must always show the reasoning, add a [bypass rule](../../extending/chat-policies.md#eligibility-bypass-rules-and-the-policy) for such requests. A custom admission policy that admits other shapes still serves only the text and its citations, so keep the default admission policy when you serve.

`IChatReplayFactory` builds the response and the stream updates. Its default is `ChatReplayFactory`; register your own in dependency injection to change the shape (for example to add your own marker). If a factory throws or returns nothing, the hit is not served: the provider is called once instead, and the outcome is `HitRejected` with code `replay_error` and fallback stage `replay`. For streaming, every update is built before the first one is sent, so a factory that fails part way also falls back to the provider. A served stream is never cut short and nothing is sent twice.

### The hit verifier

`IChatHitVerifier` (`src/Semdis.Extensions.AI/Interfaces/IChatHitVerifier.cs`) is an optional last check on a hit. It receives a `ChatHitCandidate` (the request, the cached question, the cached answer and its `Sources`, the match kind and the similarity) and returns a `ChatHitVerdict` (accept, or reject with a short code). Derive from `ChatHitVerifierBase` and write `VerifyCoreAsync`. Register with `UseHitVerifier(...)` on the chat builder, or as a service (`IChatHitVerifier`, keyed by cache name or unkeyed). There is **no verifier by default**.

A singleton client takes a verifier that comes from dependency injection from a new service scope for every check, like the [scope resolver](#scope-resolution-and-multi-tenant-isolation), so it never keeps an earlier request's user and may read the user when it is created. That holds when the client is built from Microsoft's root provider itself. Another container, or your own provider that wraps the root provider, is asked for the verifier once, when the client is built: register it there as a singleton and read the user inside the check. Its creation counts against the deadline: register one that is slow to create or shares state between requests as a singleton, or pass an instance, and then read the user inside the check. `UseHitVerifier<T>()` with a type that is not registered creates one for each check and disposes it afterwards. Behind your own provider that wraps the root provider, building the client then fails, because the root would keep the disposable dependencies of every instance until the application stops: pass an instance, register the type as a singleton, or build the client with Microsoft's root provider. Semdis recognises a wrapper that passes on the root's own `IServiceProvider` and `IServiceScopeFactory`, or gives itself for both; it takes any other provider for a scope and does not fail. A registration that gives `null` or fails rejects the hit, or fails the build when the client is not built from the root provider; it never means "no verifier". Only a provider that cannot tell what is registered (it has no `IServiceProviderIsService`, or no `IServiceProviderIsKeyedService` for a verifier under the cache name) can hide a missing verifier: with such a provider, call `UseHitVerifier`. When the provider reports a verifier under the cache name but does not support keyed services, building the client fails in every mode, unless you call `UseHitVerifier`.

It fails closed:

| What the verifier does | Result | Outcome and code |
|---|---|---|
| Accepts | Hit is served | `ServedExact` or `ServedSemantic` |
| Rejects | Provider called; the fresh answer is stored if the hit was semantic | `HitRejected`, code from the verdict (default `verifier_rejected`, cut to 64 characters) |
| Throws | Provider called | `HitRejected`, `verifier_error`, fallback stage `verifier` |
| Is slower than its deadline | Provider called | `HitRejected`, `verifier_timeout`, fallback stage `verifier` |
| No budget is left when it would start | Verifier not called | `HitRejected`, `budget_exhausted` |
| (The hit is semantic and below `ServeSimilarityThreshold`) | Verifier not called, provider called; the fresh answer is stored | `HitRejected`, `below_serve_threshold` |
| (The entry is only a list of sources, which your code saved through the cache) | Verifier not called, provider called; the fresh answer is stored if the hit was semantic | `HitRejected`, `no_answer` |
| (The answer was saved with sources, and `Sources:Save` is `None` now) | Verifier not called, provider called; the fresh answer replaces the entry | `HitRejected`, `sources_missing` |
| (The hit is older than `MaxServedAge`) | Verifier not called, provider called; the fresh answer is stored | `HitRejected`, `too_old` |
| (`MaxServedAge` is set, and the entry does not say when it was stored) | Verifier not called, provider called; the fresh answer is stored | `HitRejected`, `age_unknown` |

The verifier's deadline is the smaller of `Timeouts.Verifier` (100 ms) and what is left of `TotalPreProviderBudget`. The call is raced against the clock, so a verifier that ignores its cancellation token still cannot hold the caller up. After a semantic hit was rejected, the fresh answer is stored, so the same question is an exact hit next time. An exact hit that the verifier rejected is **not** replaced, so it costs one verifier call per request until it expires or you [remove it](#removing-a-cached-answer). Rejection codes can be unbounded, so they appear in `ChatCacheOutcome.RejectionCode` and logs, never as a metric tag.

### More than one match

The closest cached question is not always the right one. With `MaxCandidates` above 1 (at most 8), Serve tries the next closest when it refuses a match, for whatever reason:

```csharp
services.AddSemdisChat("support", configure: chat => chat
    .Configure(o =>
    {
        o.Mode = SemdisChatMode.Serve;
        o.MaxCandidates = 3;
    })
    .UseHitVerifier(new NumberAndNegationVerifier()));
```

- **Every match passes the same checks**, its own age included. All of them are above the cache's threshold and come from the scope of the request.
- **They share the time.** `Timeouts.Verifier` is one deadline for all checks of a request, so more matches never make a caller wait longer. A verifier that asks a model rarely does more than one check in 100 ms: raise the timeout, and `TotalPreProviderBudget` with it, or the setting does little.
- **A verifier that fails or is too slow is not asked again** in the same request.
- **The outcome names the match that was served.** When none is, it names the best one and says why that one was refused.
- The default is 1, which makes the same store calls as before. A store of your own gives one match until it implements [`FindCandidatesAsync`](../abstractions/README.md#several-candidates), and so does a cache that hides its engine.

### Numbers and negation

An embedding model places "a plan for 5 users" and "a plan for 50 users" very close together, and "can I" next to "can I not". `NumberAndNegationVerifier` (`src/Semdis.Extensions.AI/Verification/`) refuses such semantic hits without a model call: with code `numbers_differ` when the numbers of the two questions are not the same in the same order, and with `negation_differs` when only one question has a negation. Set `Next` to a verifier of your own that decides about the rest:

```csharp
.UseHitVerifier(new NumberAndNegationVerifier { Next = myJudge })
```

`Next` is kept as long as this verifier, so it must not hold the user or a service of one request. It is off by default, and it knows little. **A hit that passes is not proven right:**

- **English only for words.** Digits are compared in every language. The number words it knows are "two" to "twelve", the tens, "hundred", "thousand", "million" and "billion". It does not know "one" or "thirteen" to "nineteen". Negation in another language is not seen, so such a hit passes.
- It does not see units ("5 mg" and "5 g"), "am" and "pm", names, or opposites ("enable" and "disable").
- It can refuse a good hit ("1,000" and "1000", ".5" and "0.5", "one" and "1", "twenty five" and "25"). That costs one provider call, and then the question has its own entry.

### The age of a served answer

```csharp
services.AddSemdisChat("faq", configure: chat => chat.Configure(o =>
{
    o.Mode = SemdisChatMode.Serve;
    o.MaxServedAge = TimeSpan.FromHours(6);
}));
```

A hit that was stored more than six hours ago is not served. That request calls the provider once and its answer is stored, so the next one is served again. The request that meets the old answer waits for the provider: Semdis never refreshes in the background ([why](../../decisions/0012-serve-mode.md#amendment-of-2026-12-28-a-limit-on-the-age-of-a-served-answer)).

- **It is not a time to live.** `EntryTimeToLive` is fixed when an answer is stored. `MaxServedAge` is checked when it is served, so it also applies to answers that are stored already, and you can change it while the application runs. It removes nothing.
- **With [`MaxCandidates`](#more-than-one-match) above 1** a younger match that is a little less close is tried first.
- **An old exact hit is replaced. An old semantic hit is not:** the fresh answer is stored under the new question, and the old entry stays until it expires.
- **Choose it from real numbers.** `ChatCacheOutcome.MatchedEntryAge` is the age of the entry a request matched, in Observe mode too.
- **Use minutes, not seconds.** The age is the clock of this process minus that of the store, so two servers whose clocks differ see it wrong by that difference.
- Every store in this repository says when an entry was stored. With a store of your own that gives other ids than version 7 UUIDs, nothing is served while this option is set (`age_unknown`).

### Streaming in Serve mode

- **Hit:** the cached text is replayed as a sequence of `ChatResponseUpdate`, `ReplayChunkChars` characters each (32 default, never splitting a surrogate pair). An answer with citations is one update, because their positions count from the start of the content they are on. The first update has the assistant role and the markers, the last one has finish reason `Stop`. The chunks are sent back to back, with no typing delay. `ToChatResponseAsync` rebuilds the cached answer from them. The outcome is published before the first update, so its overhead is the time to the first token.
- **Miss:** the provider's stream is passed through untouched. Admission runs only after a clean end. A stream that failed, was cancelled, was abandoned by the consumer, ended without finish reason `Stop`, or went over `MaxStreamBufferChars` is never stored.
- `ObserveStreaming = false` still makes every streaming request bypass, in Serve mode too. (The name is kept so existing configuration keeps working.)

### Before you turn Serve on

- Entries admitted earlier in Observe are served after you switch (a warm start). Entries are matched by scope, request fingerprint and embedder identity, exactly as before.
- Semantic hits depend on the embedder and `SimilarityThreshold`. If you changed either since you measured, measure again.
- `UnsetTemperature` is still `Bypass`, so a pipeline that never sets a temperature is never served (see the open decision below).

## Observers and outcomes

Every request, including bypasses, failures and cancellations, produces one `ChatCacheOutcome` (`src/Semdis.Extensions.AI/Observation/ChatCacheOutcome.cs`). Its kind is one of `Bypassed`, `WouldHitExact`, `WouldHitSemantic`, `WouldMiss`, `CacheUnavailable`, `ServedExact`, `ServedSemantic`, `HitRejected` (an open set). It carries cache name, mode, bypass reason, rejection code (only for `HitRejected`), match kind, similarity, matched entry id and [age](#the-age-of-a-served-answer), [removal handles](#removing-a-cached-answer), admission result and code, provider result, fallback stage and reason, the token counts of the fresh response, [those of the matched answer](#how-many-tokens-a-hit-saved), and three durations: overhead, probe and provider.

To receive outcomes, implement `ISemdisChatObserver.OnOutcome(in ChatCacheOutcome)` or derive from `SemdisChatObserverBase`, which routes by kind (`OnBypassed`, `OnWouldHit`, `OnWouldMiss`, `OnCacheUnavailable`, `OnServed`, `OnHitRejected`, `OnOther`). Register with `AddSemdisOutcomeObserver<T>()` or `AddObserver` on the builder. Observers are called inline, so keep them fast.

The outcome intentionally has **no** tenant, scope, fingerprint or vector fields. The question is included only when `CaptureText` is on (see [telemetry](../telemetry/README.md)).

With `CaptureText` on, a would-hit, served or rejected hit also carries `MatchedQuestion`: the cached question it matched, cut to `MaxCapturedChars`. Read it next to `Question` to judge whether the two ask the same thing before you turn Serve on. **It is the text of an earlier request from the same scope, so another user may have written it.** It is on the outcome only, never in metrics, traces or logs; if your observer writes it somewhere, protect that place like the cache itself.

### Review samples

In Observe mode a would-be hit has two answers: the cached one, and the fresh one that the caller got. With `CaptureReviewSamples` on, the outcome of a semantic would-hit carries both, with both questions and the similarity (`ChatCacheOutcome.Review`), so that a person or a model can decide whether the cached answer was right. The guide goes from there [to a threshold](../../guides/choosing-a-threshold.md#calibrate-with-your-own-traffic).

- **It hands out the words of other users.** The cached question and answer come from an earlier request in the same scope, never from another scope. They are on the outcome only, never in metrics, traces or logs. But `ToString` prints them, so an observer that logs the whole outcome logs them too. Protect the place where you save samples like the cache itself.
- **It is off by default and does not need `CaptureText`**, which also writes the question to a trace and a debug log.
- **Each text is cut to `MaxCapturedChars`** (256 by default). Raise it to 4096, because an answer that is cut can mislead whoever checks it.
- There is no sample for an exact hit, for an answer that the admission policy would not store (one that was cut off, for example), or in Serve mode.

### Near misses

`Similarity` tells how close a hit was. To see how close a *miss* was, set `NearMissFloor` below the threshold of the cache:

```csharp
services.AddSemdisChat("faq", configure: chat => chat.Configure(o => o.NearMissFloor = 0.6f));
```

A miss then has `NearMissSimilarity` when a cached question reached the floor, and the metric `semdis.chat.near_miss.similarity` collects these numbers. Many near misses just below the threshold mean that a lower threshold would find more. Whether those would be right is another question: see [choosing a threshold](../../guides/choosing-a-threshold.md#how-close-were-the-misses).

- **It is still a miss.** The provider is called, the answer is stored, and nothing below the threshold is ever served.
- **Which question it was** is in `NearMissQuestion`, only with `CaptureText` on. Like `MatchedQuestion` it may be another user's words, from the same scope. It is on the outcome only.
- Off by default, and then the lookup is the same as before. With a database store, a lookup that finds only near misses can take longer. Without engine access to the cache none are reported.

### Removing a cached answer

A user reports a wrong or personal answer. The outcome carries two handles (`IChatEntryHandle`, `src/Semdis.Extensions.AI/Interfaces/IChatEntryHandle.cs`), each with the `EntryId` and `RemoveAsync`:

| Outcome member | The entry | Set when |
|---|---|---|
| `MatchedEntry` | The one a hit matched | Served, would-hit and rejected hits |
| `StoredEntry` | The one this request stored or replaced | Admission wrote the fresh answer |

The answer your user saw is behind `MatchedEntry` for a served answer and behind `StoredEntry` for a fresh one. In Observe mode, and after a rejected hit, `MatchedEntry` is a cached answer the user did **not** see; remove it too if it is wrong.

The outcome goes to observers, not to your calling code. One way to bring the handle back is an object per chat call:

```csharp
public sealed class AnswerFeedback
{
    public static readonly AsyncLocal<AnswerFeedback?> Current = new();

    public IChatEntryHandle? Entry { get; set; }
}

public sealed class KeepHandle : SemdisChatObserverBase
{
    public override void OnOutcome(in ChatCacheOutcome outcome)
    {
        if (AnswerFeedback.Current.Value is { } feedback)
        {
            feedback.Entry = outcome.Kind is ChatOutcomeKind.ServedExact or ChatOutcomeKind.ServedSemantic
                ? outcome.MatchedEntry
                : outcome.StoredEntry;
        }
    }
}

// Around one call:
var feedback = new AnswerFeedback();
AnswerFeedback.Current.Value = feedback;
ChatResponse response;
try
{
    response = await client.GetResponseAsync(messages, options, cancellationToken);
}
finally
{
    AnswerFeedback.Current.Value = null; // or a later chat call would replace this answer's handle
}

// Later, on "this answer is wrong":
if (feedback.Entry is { } entry)
{
    await entry.RemoveAsync(cancellationToken);
}
```

Use a new object for every chat call, also for a second call in the same request, such as one that writes a title. For a streamed answer, clear `Current` after you have read the whole stream: the outcome is published when the stream ends.

Limits:

- **A handle lives in this process.** You cannot save it, send it to another instance or use it after a restart, even when the entry itself is in PostgreSQL. Keep handles only as long as you need them, for example in a bounded map by your message id.
- **It removes one entry.** The same wrong answer may also be cached under another wording, model or system prompt, so the next request can still hit a close entry; remove that one through its own `MatchedEntry`. When the next request does call the provider, the provider can give the same answer again.
- `RemoveAsync` returns `false` when the store no longer holds the entry (removed, replaced or evicted). An expired entry is never served, but until the store cleans it up it can still be removed, with `true`. A store failure is thrown.
- `StoredEntry` is `null` when a write was given up at its deadline, although the write may still reach the store.
- **To remove every chat answer of a tenant**, call `RemoveTenantAsync` on the cache with the tenant id that your scope resolver returns. See [erase a tenant](../../guides/privacy-and-isolation.md#erase-a-tenant).

The handle shows nothing about the scope: printing or serialising it gives the entry id only.

### How many tokens a hit saved

The middleware saves the input and output tokens that the provider reported with each answer. A hit gives them back as `ChatCacheOutcome.MatchedUsage`:

```csharp
public sealed class SavedTokens : SemdisChatObserverBase
{
    private long _total;

    protected override void OnServed(in ChatCacheOutcome outcome) =>
        Interlocked.Add(ref _total, (outcome.MatchedUsage?.InputTokens ?? 0) + (outcome.MatchedUsage?.OutputTokens ?? 0));
}
```

The counter `semdis.chat.saved.tokens` adds up the same numbers, and the [dashboard](../dashboard/README.md) shows them as "Tokens saved".

- **Only served answers save anything.** `MatchedUsage` is also set on a would-hit, where it is what Serve would save, and on a rejected hit, which saved nothing. The counter has neither. Before you serve, you can also read `semdis.chat.tokens` with `semdis.outcome=would_hit`.
- **After a semantic match it is an estimate:** the question that was asked would have cost a little more or less.
- **The total is a lower bound.** It is `null`, and counts nothing, for an answer stored before Semdis saved the tokens, for a store that does not keep them (every store in this repository does), and when the provider reported none. Many providers report the tokens of a stream only when asked.

## Failure isolation

The rule is simple: **the cache is never the reason a request fails.**

| What goes wrong | What happens |
|---|---|
| Eligibility, fingerprint or resolver throws | Request bypasses; provider called normally |
| Scope, lookup, embedding or admission is slow or throws | Stage is abandoned, counted in `semdis.chat.fallbacks`, provider still gets your data |
| Probe is unfinished when the provider returns | Outcome is `CacheUnavailable`; nothing admitted |
| Store call blocks | Admission runs on the thread pool and is raced against the admission deadline; the response is not held up |
| (Serve) The probe or the hit check is slow or fails | The provider is called once with your data. The wait is capped by `TotalPreProviderBudget` |
| (Serve) The hit verifier rejects, throws or times out | The hit is not served; the provider is called once; outcome `HitRejected` |
| Provider throws | Exception propagates unchanged; counted in `semdis.chat.provider.errors` |
| Caller cancels | Cancellation reaches the provider unchanged; nothing is admitted |
| An observer throws | Caught, counted in `semdis.chat.observer.errors`, warning 2011 (throttled), never reaches the caller |
| Metrics, activity or log code throws | Swallowed |
| Bad options on reload | Rejected, last good options kept |

`OutOfMemoryException` is never swallowed. Repeated warnings are throttled per key (`LogThrottle`, default 30 s). Sources: `src/Semdis.Extensions.AI/Runtime/ChatRuntime.Publish.cs`, `src/Semdis.Extensions.AI/Runtime/ObserveSession.cs`.

## Durable and agent frameworks

- Keep `UseSemdis` **inside** an activity or LLM-call step, never in replayed orchestrator code. Replay would re-run the cache side effects.
- Single-turn Semantic Kernel agent steps need [an adapter](#an-adapter-for-semantic-kernel), or they bypass as `unknown_options`.
- Agent threads carry a conversation id or message history, so today they **bypass** (`conversation_id`, `multi_turn`, `tools`). Expect low hit rates for agent traffic until that changes.
- Observe writes real entries tagged `semdis:observe` (Serve writes `semdis:serve`), so use a dedicated cache name for experiments.
- A retried step that sends the same prompt again is an exact hit in Serve mode, so a retry costs one provider call in total. This is covered by a test (`ServeRetryTests`).

## Open decision: unset temperature

`UnsetTemperature` defaults to `Bypass`. A pipeline that never sets `ChatOptions.Temperature` therefore shows about 100% bypass, with reason `temperature_unset`. This is a known surprise, and whether to keep this default is **not decided** (the owner will choose).

Today you can: set a temperature in the pipeline (for example `ConfigureOptions(o => o.Temperature ??= 0.0f)` on the chat client builder), or opt in with `UnsetTemperature = Allow`. With `Allow` the fingerprint still separates an unset temperature from an explicit one. To diagnose, chart `semdis.chat.requests` by `semdis.bypass.reason`; if `temperature_unset` dominates, this is the cause.

Many reasoning models refuse a temperature, so for them only `UnsetTemperature = Allow` works. Setting `ChatOptions.Reasoning` does not change this.

## Key types

| Area | Types | Source |
|---|---|---|
| Client | `SemdisChatClient`, `SemdisChatBuilder`, `SemdisChatDependencies` | `src/Semdis.Extensions.AI/` |
| Runtime | `ChatRuntime`, `ObserveChatHandler`, `ServeChatHandler`, `ObserveSession`, `ChatProbeRunner`, `ChatReplayFactory`, `Deadline` | `src/Semdis.Extensions.AI/Runtime/` |
| Eligibility | `DefaultChatEligibilityPolicy`, `BuiltInChatBypassRules`, `ChatRequestView` | `src/Semdis.Extensions.AI/Eligibility/` |
| Fingerprint | `Sha256ChatRequestFingerprinter`, `CanonicalWriter` | `src/Semdis.Extensions.AI/Fingerprinting/` |
| Scope | `ChatScopeResolution`, `SingleTenantScopeResolver` | `src/Semdis.Extensions.AI/Scoping/` |
| Admission | `DefaultChatAdmissionPolicy`, `ChatAdmissionCandidate` | `src/Semdis.Extensions.AI/Admission/` |
| Observation | `ChatCacheOutcome`, `ChatOutcomeKind`, `SemdisChatObserverBase`, `ChatEntryHandle` | `src/Semdis.Extensions.AI/Observation/` |
| Sources | `IChatSourceProvider` (in `Interfaces/`), `ChatSourceContext` | `src/Semdis.Extensions.AI/Sources/` |
| Verification | `IChatHitVerifier` (in `Interfaces/`), `ChatHitVerifierBase`, `NumberAndNegationVerifier`, `ChatHitCandidate`, `ChatHitVerdict` | `src/Semdis.Extensions.AI/Verification/` |
| Contracts | 25 interfaces | `src/Semdis.Extensions.AI/Interfaces/` |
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
