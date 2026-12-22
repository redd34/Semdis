# Cache metrics and the local dashboard

**What this is:** the design for measuring a Semdis cache (hit rate, speed, size) and for a small web page that shows those numbers while you debug. Read it before you build or review either part.

> **PLANNED - not built yet:** nothing on this page exists in the code. Status: waiting for the owner's approval.

## Why

Semdis is about to get a faster search. Without numbers from a running cache, nobody can say whether that helped, whether the cache is too small, or why the hit rate is low. Today only the chat middleware publishes metrics. The cache itself publishes none.

The owner asked for tooling that measures efficiency and memory use, that is pluggable, and that has a small local dashboard for debugging. It must be extendable, memory safe, and ready to merge and release.

## Goals

1. Any cache on any store can report hit rate, lookup time, write results and errors. Stores that track their own size, like the in-memory one, also report entry count, size and limits.
2. One line turns it on. With it off, behaviour and speed are exactly as today.
3. A local page shows the numbers live, inside the app being debugged.
4. A new metric appears in the feed with no change to the feed.
5. Memory use of the tooling itself is bounded, whatever the traffic.

## Non-goals

- History, logins, alerts, or several servers in one view. Standard .NET metrics already work with OpenTelemetry, Grafana and similar tools.
- Any change inside `src/Semdis.InMemory`. That includes an eviction counter, which needs one. It comes with the later engine work.
- Changing cache settings, or deleting entries, from the page. It only reads.

## What would make this a failure

- The dashboard can be reached from another machine by accident.
- Question text, answers, vectors, tenant ids or scope fingerprints appear in a metric, the feed or the page.
- Turning metrics on slows lookups noticeably, keeps a dropped cache in memory, or puts load on a database.

## Approaches

| Approach | Trade-off | |
|---|---|---|
| **Standard metrics, a JSON feed, a page that reads only the feed** | A little more structure now. New panels and other consumers never touch cache code. | **Chosen by the owner** |
| Standard metrics and Grafana only | No page to build, but every developer must run Grafana to debug locally. | |
| A page that reads the store directly | Quickest, but tied to one store type, and a rewrite for any other use. | |

**Where the page lives.** The first idea was an app under `samples/`. That cannot work: .NET metrics stay inside the process that records them, so a separate app cannot see your cache. It is therefore a package, `Semdis.Dashboard`, that you add to the app you are debugging.

**On by default or opt-in.** Metrics wrap the store, which changes the type that `cache.Store` returns. `StoreSelectionTests`, `PgVectorFacadeTests` and `SampleProviderFacadeTests` check that type, and user code may too. So metrics are opt-in.

## How it fits together

```text
 your app                                               your browser
 +-----------------------------------------------+
 | cache -> MeteredStore -> real store           |
 |              | records                        |
 |              v                                |
 |         Meter "Semdis"  --> OpenTelemetry etc.|
 |              | listens                        |
 |              v                                |
 |         collector --> GET /semdis/feed ----------> page draws panels
 +-----------------------------------------------+
```

Two pull requests, in this order:

1. **Metrics**: in `Semdis.Abstractions` and `Semdis`.
2. **Dashboard**: the new package `Semdis.Dashboard`.

## Part 1: metrics

### Turning it on

```csharp
services.AddSemdis(configuration).AddMetrics();   // every cache in this container
```

- `ISemdisStoreDecorator` (`Semdis.Abstractions`, `[Experimental("SEMDIS001")]`) is the plug-in point: `ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store)`. It has one method and no shared behaviour, so it gets no base class, like `IMatchGuard`. The decision record says so.
- `CacheComposer` takes `IEnumerable<ISemdisStoreDecorator>` as a new optional last constructor argument, and applies them in registration order after the store is created. With none registered, nothing changes.
- `AddMetrics()` is an extension method on `ISemdisBuilder` that registers `MetricsStoreDecorator`. Calling it twice registers it once.
- `MeteredStore` is a public `ISemdisStore` with an `Inner` property for code that needs the real store. Without dependency injection, construct it by hand and pass it to the `SemdisCache` constructor.

### What is recorded

All instruments belong to a meter named `Semdis`, so `AddMeter("Semdis")` finds these and the chat metrics together. Every instrument carries `semdis.cache.name`.

| Instrument | Kind, unit | Other tags |
|---|---|---|
| `semdis.cache.lookups` | Counter, `{lookup}` | `semdis.stage`: `exact`, `semantic`. `semdis.result`: `hit`, `miss`, `cancelled`, `error` |
| `semdis.cache.lookup.duration` | Histogram, `s` | same as above |
| `semdis.cache.writes` | Counter, `{write}` | `semdis.result`: `stored`, `replaced`, `rejected_too_large`, `rejected_stale_scope`, `cancelled`, `error` |
| `semdis.cache.write.duration` | Histogram, `s` | same as above |
| `semdis.cache.removals` | Counter, `{entry}` | `semdis.reason`: `entry`, `tag`, `scope`, `expired` |
| `semdis.cache.errors` | Counter, `{error}` | `semdis.operation`: `version`, `exact`, `semantic`, `write`, `remove`, `compact`. `error.type`: the exception type name |
| `semdis.cache.entries` | Observable gauge, `{entry}` | none |
| `semdis.cache.size` | Observable gauge, `By` | none |
| `semdis.cache.entries.limit`, `semdis.cache.size.limit` | Observable gauge | none. Not reported when there is no limit |

Histogram buckets run from 1 microsecond to 1 second: 1, 5, 10, 25, 50, 100, 250 and 500 microseconds, then 1, 2.5, 5, 10, 25, 50, 100, 250 milliseconds and 1 second.

Rules:

- **Hit rate** is all hits divided by the exact lookups that finished (`hit` or `miss`). Failed and cancelled ones are left out. It works because the cache facade and the chat middleware try the exact lookup first on every request. Code that calls `FindSimilarAsync` directly breaks that assumption, so the page also shows each stage on its own.
- **A hit means "found", not "served".** In Observe mode the chat middleware looks answers up without using them. Answers actually served come from `semdis.chat.requests` with `semdis.outcome=served`.
- `expired` counts only what `CompactAsync` removes. Entries dropped by a write or by eviction are not counted yet. The docs must say so.
- **Errors have their own counter**, because the first store call of a request is usually `GetScopeVersionAsync`. If a database is down, that call fails and no lookup ever runs, so lookup counts alone would look like no traffic.
- `cancelled` means the token was cancelled by anyone, including a chat deadline. `semdis.chat.fallbacks` with `semdis.reason=timeout` tells deadlines apart. Cancelled calls are not errors.
- `StoreAsync` returns no status, so its writes count as `stored` even when they replace. Nothing in `src/` calls it through a cache.
- Exceptions pass through unchanged. `OperationCanceledException` counts as `cancelled`, `CacheEntryTooLargeException` as `rejected_too_large`, anything else as `error`.
- **Entry count, size and limits are reported only for stores with `StoreCapabilities.SizeLimits`**, because those track their own size. The PostgreSQL store does not: its `GetStatsAsync` scans the whole table and may create it first, which a monitoring tool must never cause. The page says "not available for this store".
- A gauge callback cannot wait. If such a store does not answer at once, the gauges report nothing for that cache and stop asking.
- Several live caches can share a name (`SemdisCache.Create(generator, threshold)` always uses `default`). Their entries, sizes and limits are added up. A limit is left out unless every one of them has it.

### Working with the erasure change

A parallel change adds an "erase a customer's data" call to every store. If it lands on `ISemdisStore`, `MeteredStore` must forward it. A test checks by reflection that `MeteredStore` itself implements every `ISemdisStore` member. Without it, a member with a default body would silently skip the real store. Whichever change merges second adds the forwarding.

## Part 2: the dashboard

### Turning it on

```csharp
builder.Services.AddSemdisDashboard();   // also turns metrics on
app.MapSemdisDashboard();                // page at /semdis, feed at /semdis/feed
```

The collector starts listening when the page is mapped, not before. So where the page is not mapped, `AddSemdisDashboard()` does no more than `AddMetrics()`.

A new package, `Semdis.Dashboard`, references `Semdis` and the ASP.NET Core shared framework. It has no other dependencies. No other Semdis package may reference it, and an architecture test checks that.

### The feed

`GET /semdis/feed` returns every current value on the `Semdis` meter, plus the process's live heap size and working set. Those two are read directly (`GC.GetTotalMemory(false)` and `Environment.WorkingSet`), because the runtime's own heap metric only changes when a garbage collection runs.

```json
{
  "schema": 1,
  "instance": { "id": "0b6f...", "startedAt": "2026-12-22T10:00:00Z", "semdisVersion": "0.1.0-preview.4", "runtime": ".NET 10.0.16", "architecture": "Arm64" },
  "at": "2026-12-22T10:05:00Z",
  "droppedSeries": 0,
  "process": { "heapBytes": 48211032, "workingSetBytes": 176160768 },
  "metrics": [
    { "name": "semdis.cache.lookups", "kind": "counter", "unit": "{lookup}",
      "series": [ { "tags": { "semdis.cache.name": "faq", "semdis.stage": "exact", "semdis.result": "hit" }, "value": 1042 } ] },
    { "name": "semdis.cache.lookup.duration", "kind": "histogram", "unit": "s",
      "series": [ { "tags": { "semdis.cache.name": "faq", "semdis.stage": "exact", "semdis.result": "hit" }, "count": 1042, "sum": 0.0021, "bounds": [0.000001, 0.000005], "counts": [900, 140, 2] } ] }
  ]
}
```

- **Generic on purpose.** The feed does not know individual metrics, so a new one on the `Semdis` meter appears by itself.
- `startedAt` is when the collector started, not the process. Counters and histograms are totals since then, so traffic from earlier startup work is not included. A reader works out rates from two readings, and starts again when `instance.id` changes.
- `schema` goes up only for a breaking change. Adding a field is not breaking.
- The machine name is not included.

### The page

One static page, embedded in the package: plain HTML, CSS and JavaScript, with no framework, no build step and nothing loaded from the internet. It reads the feed every 2 seconds and keeps the last 15 minutes in the browser tab.

```text
 Semdis dashboard            cache [ faq v ]        live, updated 1 s ago
 +-------------+-------------+--------------+-----------------------+
 | Hit rate    | Lookups/s   | Lookup p95   | Size                  |
 |   63 %      |   118       |   0.21 ms    | 412 MB of 512 MB      |
 +-------------+-------------+--------------+-----------------------+
 | Hit rate over time          | Lookup time over time (p50, p95)   |
 |   exact / semantic          |   exact / semantic                 |
 +-----------------------------+------------------------------------+
 | Entries and size over time  | Process memory over time           |
 +-----------------------------+------------------------------------+
 | Writes and errors           | Chat: served, would-hit, fallbacks |
 +-----------------------------+------------------------------------+
```

- The chat panel appears only when chat metrics are present.
- Percentiles are estimates from histogram buckets, and the page says so.
- It has a clear message for each of these states: no cache yet, no traffic yet, size not available for this store, feed unreachable, app restarted.
- Panels are entries in one list in the script. Adding one means adding an entry.
- It works in light and dark mode and with a keyboard, and never uses colour alone to carry meaning.

### Safe by default

- Outside the `Development` environment, `MapSemdisDashboard()` maps nothing and logs one warning. `AllowOutsideDevelopment` overrides that.
- It answers only requests from the same machine that also ask for a local host name. The second check stops a website you visit from reading the feed through your browser. Everything else gets a 404. `AllowRemoteRequests` overrides both checks.
- A reverse proxy on the same machine makes remote visitors look local. The docs must warn about this next to both overrides, and show `RequireAuthorization()`, which works because the method returns the standard endpoint builder.
- Responses carry a strict content security policy and `no-store`, and no cross-origin headers. Names from the feed are inserted as text, never as HTML.

## Memory safety

These are requirements, each with a test.

| Requirement | How it is checked |
|---|---|
| No `unsafe` code, and `AllowUnsafeBlocks` stays off | Project settings |
| Metrics add no allocations to an in-memory lookup, whether or not anything is listening | Allocation test on exact and semantic lookups |
| Metrics and the dashboard never keep a dropped cache alive | Create and drop 1,000 caches, collect, and check they are gone |
| The collector holds at most 2,000 series. Further ones are dropped and counted in `droppedSeries` | Test with 10,000 distinct tag sets |
| Nothing is stored per question, scope or tenant | Test that records traffic from many scopes, and checks that the series count does not grow |
| No secret text in the feed | Test with marker strings in every scope field, question, answer and tag, searched for in the feed |
| The collector listens only while the page is mapped, and stops when the app stops | Test without mapping, and on host shutdown |
| Reading metrics never calls a store that lacks `SizeLimits` | Test with a store that records its calls |
| The browser keeps a fixed number of points | Fixed-size buffer in the script |

Speed targets, measured with the existing benchmark project on one machine and recorded in the docs: at most 10 ns added to an exact hit when nothing is listening, and at most 250 ns when the dashboard is.

## Ready to merge and release

Each pull request must have:

- `eng/lint.sh` passing locally, and CI passing on Linux, Windows and macOS
- tests for every rule above, with the store conformance kit also run against a `MeteredStore`
- `PublicAPI.Unshipped.txt`, the changelog, the telemetry page and the configuration page updated
- a decision record: metrics as an opt-in store decorator (first), dashboard safety defaults (second)

The dashboard pull request also adds:

- the new package to the solution, structure tests, mutation-testing matrix and README package table
- a check in `eng/verify-packages.sh` that the page is inside the package
- `samples/Semdis.DashboardSample`, a small web app with made-up traffic, because the two existing samples are console apps

Both can go in any preview. The new `CacheComposer` constructor argument needs no source changes, but code compiled against an older preview must be rebuilt, so the changelog lists it under "Changed".

## Left to the builder

- How the collector stores series, as long as the limits above hold.
- Class names not given here, and file layout within the repository's rules.
- Chart drawing and the visual style, starting from the palette in the docs stylesheet.
- How the page itself is tested. At minimum, load it in a real browser against the running web sample before release.

## Related

- [Telemetry today](../../components/telemetry/README.md)
- [Store factory and capability flags](../../decisions/0011-store-factory-and-capabilities.md)
- [The engine freeze](../../decisions/0007-core-engine-frozen-until-redesign.md)
- [Privacy and isolation](../../guides/privacy-and-isolation.md)
- [Releasing](../../engineering/releasing.md)
