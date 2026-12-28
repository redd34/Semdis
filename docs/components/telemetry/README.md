# Telemetry

**What this is:** the reference for everything Semdis emits, from the caches themselves and from the chat middleware: the meter and activity source names, each metric with its unit and tags, trace activities, log events with their ids, how to connect OpenTelemetry, and the privacy switches. Read it when you build a dashboard or alert, debug "why is my hit rate low", or need to be sure nothing sensitive leaves your process.

Two parts of Semdis produce telemetry:

| Part | Emits | When | Source | Names live in |
|---|---|---|---|---|
| The cache, on any store | Metrics | Only after [`AddMetrics()`](#turn-cache-metrics-on), except [`semdis.cache.fallbacks`](#calls-that-went-on-without-the-cache) | `src/Semdis/Telemetry/` | `src/Semdis/Constants/SemdisConstants.cs` |
| The chat middleware | Metrics, traces and logs | Always, once something listens | `src/Semdis.Extensions.AI/Telemetry/` | `src/Semdis.Extensions.AI/Constants/ChatConstants.cs` |

To look at the metrics while you debug, without any other tool, add the [dashboard](../dashboard/README.md).

![Three signals from the middleware to your exporter](../../assets/images/components/telemetry-signals.svg)

*Figure 1. The chat middleware's three signals, each with one name to subscribe to. The cache metrics use the same meter name.*

## Names to subscribe to

| Signal | Name | Subscribe with |
|---|---|---|
| Metrics | Meter `Semdis` | `AddMeter("Semdis")` |
| Traces | ActivitySource `Semdis` | `AddSource("Semdis")` |
| Logs | Category `Semdis.Chat` | a log filter on that category |

The constants `SemdisCacheTelemetry.SourceName` (package `Semdis`) and `SemdisChatTelemetry.SourceName` are public, and both equal `"Semdis"`. The two packages each create their own `Meter` object with that name, so one `AddMeter("Semdis")` finds the instruments of both. The version reported is the assembly's informational version, or `0.0.0` if absent. Semdis ships **no exporters and makes no network calls**: you choose where telemetry goes.

> **Note:** the meter and the activity source share one name on purpose, so `"Semdis"` is the only string to remember. With no listener attached, activities are not even started.

## Cache metrics

These describe the cache itself, whatever store it uses and whoever calls it: your code or the chat middleware.

### Turn cache metrics on

```csharp
services.AddSemdis(configuration).AddMetrics();   // every cache in this container
```

`AddSemdisDashboard()` does this for you. Calling `AddMetrics()` twice changes nothing.

It wraps each cache's store in a `MeteredStore`, which passes every call on and records what happened. Results and exceptions come through unchanged. It is opt-in because the wrapping can be seen from outside: `SemdisCache.Store` then returns the `MeteredStore`, and the real store is its `Inner`. Change code that checks for `cache.Store is InMemoryStore`. The reasons are in [ADR 0016](../../decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md).

Without dependency injection, wrap the store by hand:

```csharp
var factory = new InMemoryStoreFactory();
var metered = new MeteredStore(store, "faq", factory.Capabilities, settings);   // settings: a StoreSettings, for the limits; may be left out
var cache = new SemdisCache("faq", metered, embedder);
```

### Instruments

Five counters, two histograms and four observable gauges. All but `semdis.cache.fallbacks` need `AddMetrics()`. Every one carries the tag `semdis.cache.name`.

| Instrument | Kind | Unit | Other tags | What it counts or measures |
|---|---|---|---|---|
| `semdis.cache.lookups` | Counter | `{lookup}` | `semdis.stage`, `semdis.result` | Store lookups. One request makes one or two: exact, then semantic if exact found nothing |
| `semdis.cache.lookup.duration` | Histogram | `s` | `semdis.stage`, `semdis.result` | Time in the store. Embedding is not included |
| `semdis.cache.writes` | Counter | `{write}` | `semdis.result`, `semdis.reason` | Store writes |
| `semdis.cache.write.duration` | Histogram | `s` | `semdis.result` | Time in the store |
| `semdis.cache.removals` | Counter | `{entry}` | `semdis.reason` | Entries removed on request or by compaction |
| `semdis.cache.errors` | Counter | `{error}` | `semdis.operation`, `error.type` | Store calls that threw |
| `semdis.cache.fallbacks` | Counter | `{failure}` | `semdis.operation`, `error.type` | Failures that `GetOrCreateAsync` went on without |
| `semdis.cache.entries` | ObservableGauge | `{entry}` | none | Entries held |
| `semdis.cache.size` | ObservableGauge | `By` | none | Estimated bytes held |
| `semdis.cache.entries.limit` | ObservableGauge | `{entry}` | none | The configured `MaxEntries` |
| `semdis.cache.size.limit` | ObservableGauge | `By` | none | The configured `MaxBytes` |

| Tag | Values |
|---|---|
| `semdis.stage` | `exact`, `semantic` |
| `semdis.result` on lookups | `hit`, `miss`, `cancelled`, `error` |
| `semdis.result` on writes | `stored`, `replaced`, `rejected_too_large`, `rejected_stale_scope`, `rejected_by_policy`, `cancelled`, `error` |
| `semdis.reason` on writes | Only with `rejected_too_large`, when a limit on sources or a database store's entry limit refused: `source_count`, `passage_length`, `source_bytes`, `entry_bytes` |
| `semdis.reason` on removals | `entry`, `tag`, `scope`, `tenant`, `expired` |
| `semdis.operation` on errors | `version`, `exact`, `semantic`, `write`, `remove`, `compact` |
| `semdis.operation` on fallbacks | `version`, `exact`, `embedding`, `semantic`, `write` |
| `error.type` | The exception type name, for example `TimeoutException`. Never the message |

Both histograms suggest the same bucket limits: 1, 5, 10, 25, 50, 100, 250 and 500 microseconds; 1, 2.5, 5, 10, 25, 50, 100 and 250 milliseconds; and 1 second. They reach low because an in-memory exact hit takes well under a microsecond.

Source: `src/Semdis/Telemetry/SemdisCacheTelemetry.cs` and `src/Semdis/Telemetry/MeteredStore.cs`.

### Hit rate

**Hit rate = all hits, exact and semantic, divided by the exact lookups that finished** (`hit` or `miss`). Failed and cancelled lookups are left out.

Exact lookups stand for requests, because the cache and the chat middleware both try the exact lookup first on every request. Do not divide by all lookups: a request that goes on to the semantic stage would count twice.

- **Code that calls `FindSimilarAsync` or `FindCandidatesAsync` on the store directly breaks this**, because it adds hits without an exact lookup. Then read each stage on its own.
- **`FindCandidatesAsync` counts as one semantic lookup**, whatever the number of candidates. It is a `hit` only when the best one reaches the threshold of the cache, so near misses do not raise the hit rate.
- **A hit means "found", not "served".** In Observe mode the chat middleware looks answers up without using them. Answers that were really served are `semdis.chat.requests` with `semdis.outcome=served`.

### Errors and cancelled calls

- **Errors have their own counter for a reason.** The first store call of a request is usually `GetScopeVersionAsync`, which is not a lookup. When a database is down, that call fails and no lookup ever runs, so the lookup counts alone look like no traffic. Alert on `semdis.cache.errors`. With [`AddCircuitBreaker()`](../hosting-and-di/README.md#circuit-breakers), whether refused calls count here depends on which of the two you add first.
- A failed lookup or write counts twice on purpose: as `semdis.result=error` on its own instrument, and in `semdis.cache.errors`.
- **`cancelled` is not an error.** It means the call's token was cancelled by anyone, including a stage deadline of the chat middleware. To tell deadlines apart, look at `semdis.chat.fallbacks` with `semdis.reason=timeout`.

### Calls that went on without the cache

When the store or the embedder fails, `GetOrCreateAsync` [calls your factory anyway](../hosting-and-di/README.md#when-the-cache-fails). No request fails, so `semdis.cache.fallbacks` is where you see it. Alert on it if you use `GetOrCreateAsync`.

- **It works without `AddMetrics()`.** It costs nothing while the cache works.
- **`embedding` is counted only here.** Errors of the embedder are in no other cache metric.
- **With `AddMetrics()`, a failing store counts in both:** once in `semdis.cache.errors` for the store call, and once here for the request that went on.
- With `ThrowOnCacheFailure`, only `write` is counted. The other failures reach your code.

### Writes

- `StoreAsync` does not say whether it replaced an entry, so it always counts as `stored`. The cache itself writes with `TryStoreAsync`, which does say.
- `rejected_too_large` also covers the `CacheEntryTooLargeException` that `StoreAsync` throws, and `rejected_by_policy` its `CacheEntryRefusedException`. They are rejections, not errors.
- A store that returns `default(StoreResult)` counts as `error`: nothing was stored and nobody said why.

### Removals and evictions

- `expired` counts only what `CompactAsync` removes, also when [`AddSweeper()`](../hosting-and-di/README.md#removing-expired-entries-on-a-timer) calls it. A sweep that fails counts in `semdis.cache.errors` with `semdis.operation=compact`. Expired entries that a later write drops are not counted.
- **Evictions are not counted.** A cache at its limit can be busy evicting while `removals` stays flat. Compare `semdis.cache.entries` with its limit instead.
- A call that removes nothing records nothing.

### Entries, size and limits

- **Only stores that report `StoreCapabilities.SizeLimits`** have these four gauges, because only those know their size cheaply. The in-memory store does. The PostgreSQL store does not: its `GetStatsAsync` scans the whole table, so it is never asked.
- **Caches that share a name are added up**, for example several made with `SemdisCache.Create(generator, threshold)`, which are all called `default`. A value is left out unless every one of them has it, so one cache without a limit hides the limit for that name.
- **A dropped cache counts until it is garbage collected.** Metrics do not keep it alive, but its entries stay in the sum until the collector gets to it.
- A gauge cannot wait. A store that does not answer at once has its query cancelled and is never asked again. One that fails is asked again at the next reading.

### Cost

With nobody listening, a lookup goes straight to the real store after one check. Metrics add no allocations to an in-memory lookup, listening or not. Measured times are in [benchmarks](../../engineering/benchmarks.md#metrics-overhead).

## Chat metrics

The rest of this page is about the chat middleware. Eight of the instruments below are counters, five are histograms and one is an observable gauge. Every instrument carries the tag `semdis.cache.name` so several caches stay separate.

| Instrument | Kind | Unit | What it counts or measures |
|---|---|---|---|
| `semdis.chat.requests` | Counter | `{request}` | Every request the middleware handled |
| `semdis.chat.tokens` | Counter | `{token}` | Tokens of **fresh provider responses**, split by would-be cache outcome |
| `semdis.chat.saved.tokens` | Counter | `{token}` | Tokens that **served answers** cost when the provider wrote them |
| `semdis.chat.provider.duration` | Histogram | `s` | Provider call time (only when the provider was called) |
| `semdis.chat.overhead.duration` | Histogram | `s` | Latency the middleware added for the caller |
| `semdis.chat.lookup.duration` | Histogram | `s` | Cache lookup time per stage |
| `semdis.chat.embedding.duration` | Histogram | `s` | Question embedding time |
| `semdis.chat.similarity` | Histogram | `1` | Similarity of semantic would-hits |
| `semdis.chat.near_miss.similarity` | Histogram | `1` | Similarity of the closest cached question below the threshold, on a miss. Only with [`NearMissFloor`](../chat-middleware/README.md#near-misses) set |
| `semdis.chat.admissions` | Counter | `{entry}` | Admission decisions (not recorded when not applicable) |
| `semdis.chat.fallbacks` | Counter | `{event}` | Cache-side stages that fell back to the provider |
| `semdis.chat.provider.errors` | Counter | `{error}` | Provider exceptions (propagated unchanged) |
| `semdis.chat.observer.errors` | Counter | `{error}` | Observers that threw |
| `semdis.chat.config.reload.failures` | Counter | `{event}` | Rejected options reloads (last good options stay) |
| `semdis.chat.mode` | ObservableGauge | `{mode}` | Current mode per cache: 0 bypass, 1 observe, 2 serve |

Source: `src/Semdis.Extensions.AI/Telemetry/SemdisChatTelemetry.cs`, publishing in `src/Semdis.Extensions.AI/Runtime/ChatRuntime.Publish.cs`.

### Tags per instrument

| Instrument | Tags (besides the cache name) |
|---|---|
| `requests` | `semdis.mode`, `semdis.outcome`, `semdis.match`, `semdis.streaming`, and `semdis.bypass.reason` when bypassed |
| `overhead.duration` | `semdis.mode`, `semdis.streaming` |
| `provider.duration` | `semdis.outcome`, `semdis.streaming` |
| `lookup.duration` | `semdis.stage` (`exact` or `semantic`), `semdis.status` |
| `embedding.duration` | `semdis.status` |
| `similarity`, `near_miss.similarity` | none |
| `admissions` | `semdis.admission.result` |
| `tokens` | `gen_ai.token.type` (`input` or `output`), `semdis.outcome`, `gen_ai.request.model` |
| `saved.tokens` | `gen_ai.token.type`, `semdis.match` (`exact` or `semantic`), `gen_ai.request.model` |
| `provider.errors` | `error.type` (exception type name) |
| `fallbacks` | `semdis.stage`, `semdis.reason` |

> **Note:** `semdis.stage` and `semdis.reason` are also used by the [cache metrics](#instruments), with other values.

Requests counted in Bypass mode (`mode_bypass`) carry only the cache name, mode, outcome and bypass reason, without `semdis.match` or `semdis.streaming`.

`observer.errors`, `config.reload.failures` and `mode` carry only the cache name.

### Tag values

| Tag | Values |
|---|---|
| `semdis.mode` | `bypass`, `observe`, `serve`, `other` |
| `semdis.outcome` | `bypassed`, `would_hit`, `would_miss`, `cache_unavailable`, `served`, `hit_rejected`, `other` |
| `semdis.match` | `exact`, `semantic`, `none` |
| `semdis.status` | `ok`, `timeout`, `error` |
| `semdis.reason` | `timeout`, `error`, `abandoned` |
| `semdis.stage` | `scope`, `exact`, `embedding`, `semantic`, `probe`, `admission`, `eligibility`, `fingerprint`, `verifier` |
| `semdis.bypass.reason` | the codes in the [chat middleware page](../chat-middleware/README.md#eligibility-which-requests-are-looked-at) |
| `semdis.admission.result` | `not_applicable`, `stored`, `replaced`, `rejected_by_policy`, `rejected_stale_scope`, `rejected_too_large`, `skipped_would_hit`, `skipped_incomplete`, `skipped_mode_changed`, `failed`, `timed_out`, `other` |

The histograms use bucket boundaries chosen for each metric (for example, overhead buckets run from 50 microseconds to 250 ms). The values are in `ChatConstants.Telemetry.Buckets`. Some SDKs need a view configured before they apply them, so check your exporter.

### Questions you can answer

- **What share of traffic is eligible?** `requests` grouped by `semdis.outcome`.
- **Why is it bypassed?** `requests` where the outcome is `bypassed`, grouped by `semdis.bypass.reason`. If `temperature_unset` dominates, see the [open decision](../chat-middleware/README.md#open-decision-unset-temperature).
- **How much would a cache save?** Count `would_hit`, and sum `tokens` where `semdis.outcome=would_hit`.
- **How much does Serve mode actually serve?** Count `requests` where `semdis.outcome=served` and `semdis.mode=serve`, split by `semdis.match`.
- **How many tokens did it save?** Sum `saved.tokens`. It is a lower bound: see [how many tokens a hit saved](../chat-middleware/README.md#how-many-tokens-a-hit-saved).
- **Would a lower threshold find more?** Look at `near_miss.similarity`. Many values just below the threshold mean yes. It does not say whether those matches are right.
- **Are hits being rejected?** Count `semdis.outcome=hit_rejected`. The reason (the verifier's own code) is deliberately not a metric tag, because verifier codes are unbounded: read it from `ChatCacheOutcome.RejectionCode` in an observer. Verifier timeouts and errors also appear in `fallbacks` with `semdis.stage=verifier`.

In Serve mode a real miss keeps the outcome `would_miss` (there is no `miss` value); the `semdis.mode=serve` tag tells it apart from Observe's hypothetical miss. A served request is counted once in `requests` and does not feed `provider.duration` or `tokens`, which are about real provider calls; semantic serves feed the `similarity` histogram.
- **Is the middleware slow?** Look at `overhead.duration` percentiles. The probe runs beside the provider call, so this should stay small.
- **Is the cache side healthy?** `fallbacks` by `semdis.stage` and `semdis.reason`, plus `observer.errors`.

## Traces (activities)

Activities are only created when something listens to the `Semdis` source (`src/Semdis.Extensions.AI/Runtime/ChatRuntime.cs`). The middleware does **not** change `Activity.Current`.

| Activity | When | Notes |
|---|---|---|
| `semdis.chat` | One per handled request | The root. Tags: cache name, mode, outcome, match, streaming, admission result, similarity, bypass reason, fallback stage and reason, `error.type`, and `semdis.question` only if `CaptureText` is on |
| `semdis.scope.resolve` | Scope stage | Child of `semdis.chat` |
| `semdis.embed` | Embedding stage | Child |
| `semdis.cache.lookup` | Exact and semantic lookups (and the degraded combined lookup) | Child |
| `semdis.cache.admit` | Storing the response | Child |

When a cache stage fails, an event named `semdis.stage_failed` (tags `semdis.stage`, `semdis.reason`) is added to the activity.

## Logs

Category `Semdis.Chat`. Event ids 2001 to 2099 are reserved for the chat middleware; 2001 to 2017 are in use. Messages are source-generated with `LoggerMessage` (`src/Semdis.Extensions.AI/Telemetry/SemdisChatLog.cs`). Repeating warnings are throttled per key (default one per 30 seconds, `LogThrottle` option), with a count of suppressed repeats.

| Id | Name | Level | Meaning |
|---|---|---|---|
| 2001 | `ChatBypassed` | Debug | A request bypassed, with the reason |
| 2002 | `ModeChanged` | Information | Mode changed on reload |
| 2003 | `BypassToggleDisabled` | Warning | A safety toggle was turned off |
| 2004 | `ChatObserved` | Debug | A request was observed (also logs the new outcomes `served` and `hit_rejected`) |
| 2005 | `ScopeResolverFailed` | Warning | The scope resolver threw |
| 2006 | `CacheStageTimedOut` | Warning | A cache stage passed its deadline |
| 2007 | `CacheStageFailed` | Warning | A cache stage threw |
| 2008 | `SlowSyncLookup` | Warning | A store call completed but ran past its stage deadline. The stage counts as a timeout, and a lookup's result is discarded. The name is kept from when only synchronous calls were measured |
| 2009 | `AdmissionSkipped` | Debug | Admission was skipped or rejected |
| 2010 | `OptionsReloadRejected` | Warning | A reload failed validation |
| 2011 | `ObserverFailed` | Warning | An observer threw |
| 2012 | `FailureDetail` | Debug | Full exception, only with `CaptureFailureDetail` |
| 2013 | `QuestionCaptured` | Debug | The question, only with `CaptureText` |
| 2014 | `ChatClientStarted` | Information | A chat client was created |
| 2015 | `EngineAccessUnavailable` | Warning | The cache lacks the engine interface, so the degraded path is used |
| 2016 | `ProviderUnknown` | Warning | Provider identity could not be determined (once per client) |
| 2017 | `NothingCached` | Warning | The setup keeps requests from being cached (temperature unset, scope unresolved, unknown fields, no question found by the question selector, or a provider-side conversation), with the remedy. For unknown options it names the options type and the property names, never values. Once per reason and client |

## Wiring OpenTelemetry

Add the OpenTelemetry packages you need to your app (Semdis does not reference them), then subscribe by name:

```csharp
services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter("Semdis"))      // plus your exporter
    .WithTracing(t => t.AddSource("Semdis"));    // plus your exporter
```

The one `AddMeter` line covers the cache metrics too, once `AddMetrics()` is on. For logs, use your normal `ILogger` provider and filter on the `Semdis.Chat` category. Any `MeterListener`-based tool can read the metrics too. The pipeline order is covered in the [chat middleware page](../chat-middleware/README.md#where-it-goes-in-the-pipeline): `UseOpenTelemetry` goes before `UseSemdis`.

> **Unknown:** the exact OpenTelemetry package names and builder method signatures were not checked against the repo, because no OpenTelemetry package is referenced here. Confirm them in the OpenTelemetry .NET documentation for your SDK version.

## Privacy

The cache metrics hold only cache names, counts, times, sizes and exception type names. No option widens that. The rest of this section is about the chat middleware.

By default, none of these appear in any log, metric or activity tag: question text, response text, vectors, credentials, tenant ids, authorization scopes, fingerprint values. The outcome type has no fields for most of them at all. There is no network telemetry.

Three options widen that, all **off** by default (`src/Semdis.Extensions.AI/Options/SemdisChatOptions.cs`):

| Option | Adds | Where | Limits |
|---|---|---|---|
| `CaptureText` | The question, truncated | `ChatCacheOutcome.Question`, activity tag `semdis.question`, debug log 2013. After a hit, also the matched cached question (an earlier request from the same scope) in `ChatCacheOutcome.MatchedQuestion`, and after a miss with `NearMissFloor` set that of the closest one in `NearMissQuestion`, and nowhere else | `MaxCapturedChars`, default 256, allowed 1 to 4096 |
| `CaptureReviewSamples` | Both questions and both answers of a semantic would-hit in Observe mode. The cached ones are from an earlier request in the same scope | `ChatCacheOutcome.Review`, and nowhere else | `MaxCapturedChars`. Independent of `CaptureText` |
| `CaptureFailureDetail` | The full exception (message and stack) | Debug log 2012 | Independent of `CaptureText` |

Why they are separate: a stack trace may contain connection strings or user data, so you can turn on question capture for debugging without also capturing exceptions, and the reverse.

Metric tags must stay low-cardinality. `semdis.question` is never a metric tag. Keep custom bypass reason codes few, because they become tag values.

## Adding telemetry

- Put all names, units, buckets, event ids and message templates in the package's constants file (`SemdisConstants` for the cache, `ChatConstants` for the chat middleware). Do not write string literals in instrument code.
- Update this page if you add a public name.
- A new tag must not carry user data.
- An instrument on the `Semdis` meter appears in the [dashboard](../dashboard/README.md#add-a-panel) by itself.

> **PLANNED - not built yet:** telemetry for a standalone Semdis server. Outcome and admission values are open sets (Serve mode already added `served` and `hit_rejected`), so build dashboards to tolerate `other`.

## Related

- [Dashboard](../dashboard/README.md): see these metrics in your browser while you debug
- [Chat middleware](../chat-middleware/README.md): outcomes, observers, bypass reasons
- [ADR 0016: cache metrics as an opt-in store decorator](../../decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md)
- [Configuration](../configuration/README.md): option reference, including `CaptureText`
- [Hosting and DI](../hosting-and-di/README.md)
- [Engineering](../../engineering/README.md): repo rules about constants and tests
- [Code flow](../../code-flow/README.md)
- [Overview](../../overview/README.md)
