# Chat policies

**What this is:** the guide to the extension points of the chat middleware in `Semdis.Extensions.AI`, the `IChatClient` decorator for Microsoft.Extensions.AI. It covers custom bypass rules, the eligibility, fingerprint and admission policies and their base classes, scope resolvers, observers, provider adapters and the probe runner. Read it when you need to change *which chat requests may use the cache*, *what makes two requests the same* or *what gets saved*.

## Safety first: how the middleware thinks

A chat answer depends on much more than the last user message: the system prompt, the model, the temperature, tools, history and provider options. Caching the wrong thing leaks data or returns wrong answers. So the middleware is built "bypass unless proven safe":

- **Eligibility** decides if a request may touch the cache at all. Anything risky (tools, images, multi-turn, high temperature, unknown options) bypasses.
- **Scope** decides whose cache it is (tenant, authorization, knowledge revision). Missing scope means bypass, never a guess.
- **Fingerprint** hashes everything that changes an answer and puts it into the scope, so different system prompts never share entries.
- **Admission** decides if a provider answer may be saved.
- **Observers** see the outcome of every request.

Today the middleware runs in `Observe` mode by default: it measures what the cache *would* have done and never changes what the caller receives (`SemdisChatMode { Bypass = 0, Observe = 1 }`, `src/Semdis.Extensions.AI/Options/SemdisChatMode.cs`). Serving cached answers is PLANNED (see the end of this page).

You configure all of it through `ISemdisChatBuilder` (`src/Semdis.Extensions.AI/Interfaces/ISemdisChatBuilder.cs`). Each part resolves as: **explicit builder call, then a service registered in DI, then the built-in default.** The scope resolver has no default.

## Registering

```csharp
// Non-DI: wrap a chat client directly
IChatClient client = new ChatClientBuilder(inner)
    .UseSemdis(cache, s => s
        .UseScopeResolver<TenantHeaderResolver>()
        .AddBypassRule(new NoSecretsRule())
        .UseAdmissionPolicy(new MinLengthAdmission())
        .AddFingerprintContributor(new RegionContributor())
        .AddObserver(new ConsoleObserver()))
    .Build();

// DI: register services, then the middleware by cache name
services.AddSingleton<ISemdisChatScopeResolver, TenantHeaderResolver>();
services.AddSemdisChat("faq", configure: c => c.AddBypassRule(new NoSecretsRule()));
services.AddSemdisOutcomeObserver<ConsoleObserver>();
```

Entry points: `ChatClientBuilder.UseSemdis(...)` (`src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs`) and `IServiceCollection.AddSemdisChat(cacheName, IConfiguration?, Action<ISemdisChatBuilder>?)` (`src/Semdis.Extensions.AI/SemdisChatServiceCollectionExtensions.cs`). The classes used in the snippets are defined below. They compile against the repo.

## Scope resolver

`ISemdisChatScopeResolver.ResolveAsync(ChatRequestView, CancellationToken)` returns a `ChatScopeResolution`: either `Resolved(tenantId, authorizationScope, knowledgeRevision)` or `Unresolved(reason)`. It runs **per request**, never at registration, so it may read ambient state such as the current user. An unresolved result makes the request bypass (`BypassReason.ScopeUnresolved`). Keep the reason a short code, never user data. There is no default, because guessing a tenant would risk mixing customers' answers.

```csharp
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Scoping;

public class TenantHeaderResolver : ISemdisChatScopeResolver
{
    public ValueTask<ChatScopeResolution> ResolveAsync(ChatRequestView request, CancellationToken cancellationToken) =>
        ValueTask.FromResult(ChatScopeResolution.Resolved("tenant-a", "role:support", "kb-2026-12"));
}
```

Builder shortcuts: `UseScopeResolver(instance)`, `UseScopeResolver<T>()`, `UseScopeResolver(Func<IServiceProvider, ...>)`, `UseScopeResolver(Func<ChatRequestView, CancellationToken, ValueTask<ChatScopeResolution>>)`, and `UseSingleTenantScope(authorizationScope, knowledgeRevision, tenantId)` for an app with one tenant (`SingleTenantScopeResolver`). The scope deadline defaults to 50 ms.

The knowledge revision is your "version of the world". Change it when your documents change, and old answers stop matching.

## Eligibility: bypass rules and the policy

`IChatEligibilityPolicy.Evaluate(ChatRequestView, SemdisChatOptions)` returns a `BypassReason?`; null means "allowed". The default, `DefaultChatEligibilityPolicy` (`src/Semdis.Extensions.AI/Eligibility/DefaultChatEligibilityPolicy.cs`), derives from `ChatEligibilityPolicyBase` and runs **built-in rules first, then your custom rules; the first reason wins.** So a custom rule can only **add** bypasses. It can never re-allow something a built-in rule blocked. That is deliberate.

| Want | Do |
|---|---|
| Add a bypass condition | Implement `IChatBypassRule` and call `AddBypassRule(rule)` |
| Turn off one built-in rule | Set a flag on `SemdisChatOptions.Bypass` (a `SemdisChatBypassToggles`, for example `Tools`, `MultiTurn`, `Temperature`). All default to on |
| Replace the whole policy | Derive from `ChatEligibilityPolicyBase` and call `ReplaceEligibilityPolicy(policy)`. Documented as advanced and unsafe: isolation becomes your responsibility |

```csharp
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

public class NoSecretsRule : IChatBypassRule
{
    public string Name => "no-secrets";

    public BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options) =>
        request.Question?.Contains("password", StringComparison.OrdinalIgnoreCase) == true
            ? new BypassReason("custom.secrets")
            : null;
}
```

Rules must be synchronous and free of I/O. `ChatRequestView` (`src/Semdis.Extensions.AI/Eligibility/ChatRequestView.cs`) gives you `Question`, `SystemTexts`, `Messages`, `Options`, `ClientMetadata`, `ModelId`, `IsStreaming` and `Settings`. `BypassReason` is a `readonly record struct` with a `Code` string; a bypass code appears in observer outcomes, so use a stable, lowercase code.

The built-in rules (tools, tool mode, non-text content, conversation id, multi-turn, unsupported role, temperature, raw representation, unknown options and properties, background responses, question length and so on) live behind `IBuiltInChatBypassRules` (`src/Semdis.Extensions.AI/Eligibility/Rules/BuiltInChatBypassRules.cs`) in a fixed, cheapest-first order. `IChatOptionsPropertyCatalog` lists the `ChatOptions` properties Semdis has decided about. Any property it does not know makes the request bypass, so a new `ChatOptions` field from a library update can never silently leak into cached answers.

## Provider adapters

A provider often adds its own options (a user tag, a region, a safety setting). Unknown options bypass by default. An `IChatProviderAdapter` says which of them are **safe to ignore** and, because it also extends `IFingerprintContributor`, must contribute the ones that **do** change the answer to the fingerprint.

```csharp
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;

public class ExampleProviderAdapter : IChatProviderAdapter
{
    public string Name => "example-provider";

    public bool AppliesTo(ChatClientMetadata? metadata) => metadata?.ProviderName == "example";

    public bool TrustsAdditionalProperty(string key) => key == "user_tag"; // does not change the answer

    public bool TrustsRawRepresentationFactory(ChatOptions options) => false;

    public void Contribute(ChatRequestView request, IFingerprintWriter writer)
    {
        object? region = null;
        request.Options?.AdditionalProperties?.TryGetValue("region", out region);
        writer.WriteString("region", region?.ToString());
    }
}
```

`TrustsRawRepresentation(object)` is a default interface method that returns false. Register with `AddProviderAdapter(adapter)`. A wrong "trusts" answer is a correctness bug: if you trust a property that changes the answer, users get someone else's answer.

## Fingerprinting

The fingerprint is a versioned hash of everything that changes a chat answer. It becomes the `RequestContext` of the `CacheScope`, so requests with a different fingerprint can never match each other.

- `IChatRequestFingerprinter.TryCompute(request, EmbedderIdentity, out ChatFingerprint)` returns false when no safe fingerprint exists (the request bypasses).
- `Sha256ChatRequestFingerprinter` is the default. It derives from `ChatRequestFingerprinterBase`, a template: it creates a writer (`CreateWriter`, virtual), calls abstract `WriteRequest` and `WriteContributors`, and returns `new ChatFingerprint(Version, HashPrefix + writer.Hash())`. Derive from it when you want a different hash or layout; bump `Version` when the layout changes.
- `IFingerprintContributor` adds fields without replacing the fingerprinter. Contributors run in ordinal name order, so `Name` must be unique. Register with `AddFingerprintContributor(c)`.

```csharp
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Interfaces;

public class RegionContributor : IFingerprintContributor
{
    public string Name => "region";

    public void Contribute(ChatRequestView request, IFingerprintWriter writer) =>
        writer.WriteString("region", "eu-west");
}
```

Rules for contributors: be **deterministic** (the same request gives the same fields on every run and machine), use a unique tag per field, and never write values that change per call (time, random ids, request ids), or nothing will ever hit. `IFingerprintWriter` offers `WriteString`, `WriteInt64`, `WriteBool` and `WriteDouble`. NaN, infinity and unpaired surrogates make the fingerprint unavailable, and the request bypasses.

## Admission policy

After the provider answers, `IChatAdmissionPolicy.Evaluate(ChatAdmissionCandidate, SemdisChatOptions)` decides whether to save it. The result is `ChatAdmissionDecision(bool Admit, string Code)`, built with `Allow` or `Reject(code)`. The candidate carries `FinishReason`, `HasNonTextContent`, `HasContinuationToken`, `BackgroundRequested`, `TextLength`, `Truncated` and `HasAssistantMessage`.

The abstract `ChatAdmissionPolicyBase` (`src/Semdis.Extensions.AI/Admission/ChatAdmissionPolicyBase.cs`) is the template. Its `Evaluate` runs five protected virtual checks in a fixed order, and the first non-null decision wins. If all return null, the answer is allowed: `CheckFinishReason`, `CheckAssistantMessage`, `CheckContent`, `CheckSize`, `CheckEmpty`. Every check returns null by default, so a policy derived directly from the base **allows everything** unless you override the checks.

The shipped `DefaultChatAdmissionPolicy` (`src/Semdis.Extensions.AI/Admission/DefaultChatAdmissionPolicy.cs`) derives from the base and overrides all five. It rejects a finish reason other than `Stop` (or a missing one when `RequireFinishReasonStop` is on), a missing single assistant message, non-text content, continuation tokens, background requests, truncated or too-long text (`MaxAdmitChars`) and empty text. It is a public, non-sealed class, so the easiest way to add a rule is to derive from it and call `base`:

```csharp
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Options;

public class MinLengthAdmission : DefaultChatAdmissionPolicy
{
    protected override ChatAdmissionDecision? CheckSize(ChatAdmissionCandidate candidate, SemdisChatOptions options) =>
        base.CheckSize(candidate, options)
        ?? (candidate.TextLength < 20 ? ChatAdmissionDecision.Reject("custom.too_short") : null);
}
```

Register with `UseAdmissionPolicy(policy)`. The admission stage has a deadline (default 100 ms).

> **Careful:** if you derive straight from `ChatAdmissionPolicyBase` you drop the default safety checks. Do that only when you have rewritten them on purpose.

## Observers

`ISemdisChatObserver.OnOutcome(in ChatCacheOutcome)` is called inline **once per request**, including bypassed, failed and cancelled ones. Keep it fast and non-blocking: exceptions are caught, counted and logged, but a slow observer slows the request.

Derive from `SemdisChatObserverBase` (`src/Semdis.Extensions.AI/Observation/SemdisChatObserverBase.cs`). It routes by `ChatOutcomeKind` to `OnBypassed`, `OnWouldHit` (exact and semantic), `OnWouldMiss`, `OnCacheUnavailable` and `OnOther`. Later versions may add outcome kinds, so unknown kinds land in `OnOther`; do not throw there.

```csharp
using Semdis.Extensions.AI.Observation;

public class ConsoleObserver : SemdisChatObserverBase
{
    protected override void OnWouldHit(in ChatCacheOutcome outcome) =>
        Console.WriteLine($"would hit {outcome.MatchKind} sim={outcome.Similarity}");

    protected override void OnBypassed(in ChatCacheOutcome outcome) =>
        Console.WriteLine($"bypassed: {outcome.BypassReason}");
}
```

`ChatCacheOutcome` (`src/Semdis.Extensions.AI/Observation/ChatCacheOutcome.cs`) carries the kind, mode, bypass reason, match kind and similarity, admission result, provider result, fallback stage and reason, model id, token counts and three durations (overhead, probe, provider). Register with `AddObserver(o)` or, with DI, `services.AddSemdisOutcomeObserver<T>()`. For built-in metrics and logs see [components: telemetry](../components/telemetry/README.md).

## The probe runner

`IChatProbeRunner.RunAsync(...)` performs the cache lookup sequence for a prepared request: resolve the scope, bind it to the embedder identity, read the scope version before any await, try the exact lookup, embed only after an exact miss, then the semantic lookup. It **never throws**; faults become fields on the returned `ChatProbe`. The default is `ChatProbeRunner.Default`.

Replace it (register `IChatProbeRunner` in DI) only for deep changes such as a different timing model for a remote store. When the cache does not implement `ISemdisCacheEngine` (a remote client), the runner takes a degraded path with one combined deadline instead of per-stage deadlines (`DegradedAsync` in `src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs`).

## Internal pieces you do not extend

`IChatRuntime`, `IObserveSession`, `IStreamAccumulator` and `ILogThrottle` are public interfaces but are internal wiring. Do not implement them. `IChatModeHandler` is not pluggable either: `SemdisChatClient` holds one `BypassChatHandler` and one `ObserveChatHandler` and picks by mode.

## Defaults worth knowing

From `src/Semdis.Extensions.AI/Constants/ChatConstants.cs`:

| Option | Default |
|---|---|
| Mode | `Observe` |
| Max temperature to cache | 0.2 |
| Unset temperature | bypass |
| Question length limit | 4096 characters |
| Admit length limit | 16384 characters |
| Require finish reason `Stop` | true |
| Timeouts | scope 50 ms, exact lookup 25 ms, embedding 300 ms, semantic lookup 50 ms, admission 100 ms |

Observed admissions are stored with the tag `semdis:observe`, and in Observe mode the middleware never returns a cached answer.

## Serve mode and streaming replay (PLANNED)

> **PLANNED - not built yet:** returning cached answers to the caller. The XML docs say a serving handler "arrives in a later phase as an additive value" of `SemdisChatMode`. Today there is no `Serve` value and no serving handler.

What exists to build on: `IChatModeHandler`, the shared `PreparedChatRequest` and the `ChatProbe` result that a serving handler would consume. What would have to change, none of it decided:

1. Add a mode value and a handler, and make `SemdisChatClient` choose handlers through a seam instead of two fixed fields.
2. **Replay streaming**: turn stored text into a believable `ChatResponseUpdate` stream (chunking, finish reason, usage) for `GetStreamingResponseAsync`.
3. Decide how to treat entries stored under `semdis:observe`, and whether serving needs a higher similarity threshold than observing.
4. Keep every eligibility, scope and fingerprint rule: serving makes mistakes visible to users, so the safety model matters more, not less.

## Related

- [Extending Semdis](README.md)
- [Embedders](embedders.md)
- [Servers and hosting](servers-and-hosting.md), for a remote cache behind the middleware
- [Components: chat middleware](../components/chat-middleware/README.md)
- [Components: telemetry](../components/telemetry/README.md)
- [Code flow](../code-flow/README.md)
- [Decisions](../decisions/README.md)
