# Telemetry

**What this is:** the reference for everything the chat middleware emits: the meter and activity source names, each metric with its unit and tags, trace activities, log events with their ids, how to connect OpenTelemetry, and the privacy switches. Read it when you build a dashboard or alert, debug "why is my hit rate low", or need to be sure nothing sensitive leaves your process.

Telemetry is produced by the chat middleware package (`src/Semdis.Extensions.AI/Telemetry/`). All names live in `src/Semdis.Extensions.AI/Constants/ChatConstants.cs`. The meter and activity source are created in `src/Semdis.Extensions.AI/Telemetry/SemdisChatTelemetry.cs`. That is the only place in `src/` that creates a `Meter` or `ActivitySource`, so the cache engine itself emits no metrics today.

![Three signals from the middleware to your exporter](../../assets/images/components/telemetry-signals.svg)

*Figure 1. Metrics, traces and logs each have one name to subscribe to.*

## Names to subscribe to

| Signal | Name | Subscribe with |
|---|---|---|
| Metrics | Meter `Semdis` | `AddMeter("Semdis")` |
| Traces | ActivitySource `Semdis` | `AddSource("Semdis")` |
| Logs | Category `Semdis.Chat` | a log filter on that category |

The constant `SemdisChatTelemetry.SourceName` is public and equals `"Semdis"`. The version reported is the assembly's informational version, or `0.0.0` if absent. Semdis ships **no exporters and makes no network calls**: you choose where telemetry goes.

> **Note:** the meter and the activity source share one name on purpose, so `"Semdis"` is the only string to remember. With no listener attached, activities are not even started.

## Metrics

Seven of the instruments below are counters, five are histograms and one is an observable gauge. Every instrument carries the tag `semdis.cache.name` so several caches stay separate.

| Instrument | Kind | Unit | What it counts or measures |
|---|---|---|---|
| `semdis.chat.requests` | Counter | `{request}` | Every request the middleware handled |
| `semdis.chat.tokens` | Counter | `{token}` | Tokens of **fresh provider responses**, split by would-be cache outcome |
| `semdis.chat.provider.duration` | Histogram | `s` | Provider call time (only when the provider was called) |
| `semdis.chat.overhead.duration` | Histogram | `s` | Latency the middleware added for the caller |
| `semdis.chat.lookup.duration` | Histogram | `s` | Cache lookup time per stage |
| `semdis.chat.embedding.duration` | Histogram | `s` | Question embedding time |
| `semdis.chat.similarity` | Histogram | `1` | Similarity of semantic would-hits |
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
| `similarity` | none |
| `admissions` | `semdis.admission.result` |
| `tokens` | `gen_ai.token.type` (`input` or `output`), `semdis.outcome`, `gen_ai.request.model` |
| `provider.errors` | `error.type` (exception type name) |
| `fallbacks` | `semdis.stage`, `semdis.reason` |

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
- **How much does Serve mode actually serve?** Count `requests` where `semdis.outcome=served` and `semdis.mode=serve`, split by `semdis.match`. A served request has no provider duration and no token counts, so the token saving is an estimate from your Observe data.
- **Are hits being rejected?** Count `semdis.outcome=hit_rejected`. The reason (the verifier's own code) is deliberately not a metric tag, because verifier codes are unbounded: read it from `ChatCacheOutcome.RejectionCode` in an observer. Verifier timeouts and errors also appear in `fallbacks` with `semdis.stage=verifier`.

In Serve mode a real miss keeps the outcome `would_miss` (there is no `miss` value); the `semdis.mode=serve` tag tells it apart from Observe's hypothetical miss. A served request is counted once in `requests` and does not feed `provider.duration` or `tokens`; semantic serves feed the `similarity` histogram.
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
| 2017 | `NothingCached` | Warning | The setup keeps requests from being cached (temperature unset, scope unresolved, unknown fields, or a provider-side conversation), with the remedy. Once per reason and client |

## Wiring OpenTelemetry

Add the OpenTelemetry packages you need to your app (Semdis does not reference them), then subscribe by name:

```csharp
services.AddOpenTelemetry()
    .WithMetrics(m => m.AddMeter("Semdis"))      // plus your exporter
    .WithTracing(t => t.AddSource("Semdis"));    // plus your exporter
```

For logs, use your normal `ILogger` provider and filter on the `Semdis.Chat` category. Any `MeterListener`-based tool can read the metrics too. The pipeline order is covered in the [chat middleware page](../chat-middleware/README.md#where-it-goes-in-the-pipeline): `UseOpenTelemetry` goes before `UseSemdis`.

> **Unknown:** the exact OpenTelemetry package names and builder method signatures were not checked against the repo, because no OpenTelemetry package is referenced here. Confirm them in the OpenTelemetry .NET documentation for your SDK version.

## Privacy

By default, none of these appear in any log, metric or activity tag: question text, response text, vectors, credentials, tenant ids, authorization scopes, fingerprint values. The outcome type has no fields for most of them at all. There is no network telemetry.

Two options widen that, both **off** by default (`src/Semdis.Extensions.AI/Options/SemdisChatOptions.cs`):

| Option | Adds | Where | Limits |
|---|---|---|---|
| `CaptureText` | The question, truncated | `ChatCacheOutcome.Question`, activity tag `semdis.question`, debug log 2013 | `MaxCapturedChars`, default 256, allowed 1 to 4096 |
| `CaptureFailureDetail` | The full exception (message and stack) | Debug log 2012 | Independent of `CaptureText` |

Why they are separate: a stack trace may contain connection strings or user data, so you can turn on question capture for debugging without also capturing exceptions, and the reverse.

Metric tags must stay low-cardinality. `semdis.question` is never a metric tag. Keep custom bypass reason codes few, because they become tag values.

## Adding telemetry

- Put all names, units, buckets, event ids and message templates in `ChatConstants` (one constants file per package). Do not write string literals in instrument code.
- Update this page if you add a public name.
- A new tag must not carry user data.

> **PLANNED - not built yet:** telemetry for a standalone Semdis server, and for storage providers other than the in-memory engine. Outcome and admission values are open sets (Serve mode already added `served` and `hit_rejected`), so build dashboards to tolerate `other`. Per-hit staleness and token-savings metrics for served hits are also planned.

## Related

- [Chat middleware](../chat-middleware/README.md): outcomes, observers, bypass reasons
- [Configuration](../configuration/README.md): option reference, including `CaptureText`
- [Hosting and DI](../hosting-and-di/README.md)
- [Engineering](../../engineering/README.md): repo rules about constants and tests
- [Code flow](../../code-flow/README.md)
- [Overview](../../overview/README.md)
