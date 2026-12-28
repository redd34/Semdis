# Dashboard

**What this is:** the reference for `Semdis.Dashboard`, a small package that adds a read-only page to your ASP.NET Core app, so you can see what its caches are doing while you debug. It covers how to turn it on, what each view shows, who may open it, the JSON feed behind it, how to add a panel, and what each message on the page means. Read it before you turn the dashboard on anywhere but your own machine.

The dashboard listens to the `Semdis` meter inside your app and shows the numbers described in [telemetry](../telemetry/README.md). It is a debugging tool for one process. For production monitoring, send the same meter to your own system with OpenTelemetry.

## Try it from an empty folder

This takes about two minutes and needs no API key. If your app already uses Semdis, go to [Turn it on](#turn-it-on) instead.

**1. Create a web app and add the package.** It brings `Semdis` with it.

```sh
dotnet new web -o faq-app
cd faq-app
dotnet add package Semdis.Dashboard --prerelease
```

**2. Replace `Program.cs` with this:**

```csharp
using Microsoft.Extensions.AI;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, WordEmbedder>();
builder.Services.AddSemdis()
    .AddCache("faq", cache => cache.Configure(options => options.SimilarityThreshold = 0.8f)); // how alike two questions must be
builder.Services.AddSemdisDashboard();

var app = builder.Build();
app.MapSemdisDashboard();

app.MapGet("/ask", async (string q, [FromKeyedServices("faq")] ISemdisCache faq, CancellationToken stop) =>
{
    ISemdisScopedCache cache = faq.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "faq:v1" });
    CacheLookupResult found = await cache.GetAsync(q, cancellationToken: stop);
    if (found.Entry is { } entry)
    {
        return $"{found.MatchKind} hit: {entry.Response.Text}";
    }

    var answer = new CachedResponse($"The answer to '{q}'"); // call your model here
    await cache.SetAsync(q, answer, cancellationToken: stop);
    return $"Miss, now stored: {answer.Text}";
});
app.Run();

// Stands in for a real embedding model: questions that share most of their words are similar.
sealed class WordEmbedder : IEmbeddingGenerator<string, Embedding<float>>
{
    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(values.Select(Embed)));

    // The cache asks for the name of the model and the length of its vectors.
    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceType == typeof(EmbeddingGeneratorMetadata) ? new EmbeddingGeneratorMetadata("example", null, "word-count", 512) : null;

    public void Dispose() { }

    private static Embedding<float> Embed(string text)
    {
        var vector = new float[512];
        foreach (string word in text.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            vector[(uint)word.GetHashCode() % 512]++;
        }

        return new Embedding<float>(vector);
    }
}
```

**3. Run it on a fixed port:**

```sh
dotnet run --urls http://localhost:5210
```

**4. Open `http://localhost:5210/semdis`, then ask three questions** in another terminal or browser tab:

```sh
curl "http://localhost:5210/ask?q=how+do+I+reset+my+password"
curl "http://localhost:5210/ask?q=how+do+I+reset+my+password"
curl "http://localhost:5210/ask?q=how+do+I+reset+the+password"
```

They answer with a miss, an exact hit and a semantic hit. Within two seconds the dashboard shows a hit rate of 66.7%.

For real use, register your own `IEmbeddingGenerator<string, Embedding<float>>` instead of `WordEmbedder`, and [choose the threshold](../../guides/choosing-a-threshold.md) for it.

## Turn it on

In an ASP.NET Core app that already uses Semdis, add the package and two lines:

```sh
dotnet add package Semdis.Dashboard --prerelease
```

```csharp
builder.Services.AddSemdis(builder.Configuration.GetSection("Semdis"))
    .AddCache("faq");                    // your caches, as they are now
builder.Services.AddSemdisDashboard();   // registers it and turns cache metrics on

WebApplication app = builder.Build();
app.MapSemdisDashboard();                // the page at /semdis, the feed at /semdis/feed
app.Run();
```

Run the app and open `/semdis` on the address it listens on.

- `AddSemdisDashboard` may come before or after `AddSemdis`. It calls `AddMetrics()` for you, which [wraps every store](../hosting-and-di/README.md#store-decorators).
- `MapSemdisDashboard("/tools/cache")` serves the page somewhere else. The feed is always `/feed` below it.
- Nothing is measured for the dashboard until it is mapped. The counters start at that moment and stop when the app stops.
- The chat middleware needs no extra step: its numbers are on the same meter, so they appear by themselves.

**To see it with traffic**, run the sample. All its traffic is made up, so it needs no API key and no network:

```sh
dotnet run --project samples/Semdis.DashboardSample
```

Then open `http://localhost:5210/semdis`. It runs three caches: `faq`, `product-search` and `assistant`, which sits behind the chat middleware in Serve mode.

## The views

The page asks for the feed every two seconds and keeps the last 15 minutes in the browser tab. Reloading the page starts the charts again. Until it has seen a whole window, the page says how much it has seen, for example "in the last 36 s".

| View | What it shows |
|---|---|
| **Overview** | Hit rate, lookups per second, lookup p95 and size at the top, and the [tokens saved](../chat-middleware/README.md#how-many-tokens-a-hit-saved) once the chat middleware has served an answer. Below: hit rate, lookup time, lookups, writes and errors, entries, size and process memory over time, and totals of writes and removals. Errors by operation appear once there are errors, and the chat panels once the chat middleware has reported something. |
| **Caches** | One row per cache: hit rate, lookups per second, trend, p95, entries, size and errors. Click a heading to sort, or a cache to open it in Overview. |
| **Metrics** | Every series in the feed with its tags, trend and current values, and a search box. An instrument the page has never heard of appears here without any change to the page. |

Controls: the cache to look at, a window of 1, 5 or 15 minutes, **Pause** and **Resume**, **Copy JSON** (the last feed the page read), the theme, and a list of keyboard shortcuts (`?`), which you can switch off there. The view and the chosen cache are in the address, so you can bookmark them.

How to read the numbers:

- **Hit rate** is all hits divided by the exact lookups that finished. A hit means an answer was found, not that it was served. See [how hit rate is defined](../telemetry/README.md#hit-rate).
- **Percentiles are estimates.** They come from histogram buckets, so the real value lies somewhere in the same bucket.
- **Expired** counts only what `CompactAsync` removes, and evicted entries are not counted. See [removals](../telemetry/README.md#removals-and-evictions).
- **Tokens saved** is what the served chat answers cost when the provider wrote them. Answers that were stored without their tokens count nothing.
- **Process memory** is the whole app, not only Semdis.

Every line has its own colour and dash, and the main lines a marker, and every status its own shape and word, so nothing depends on telling colours apart. Each chart can also be shown as a table.

## Who may see it

The page shows cache names, traffic and error types. It never shows questions, answers, tenants or scopes ([what it shows and does not show](../../guides/privacy-and-isolation.md#what-metrics-and-the-dashboard-show)). The defaults still suit local debugging and nothing else ([ADR 0017](../../decisions/0017-dashboard-safety-defaults.md)):

| Default | What it means |
|---|---|
| Only in Development | In any other environment `MapSemdisDashboard()` maps nothing and logs one warning (event 3001). |
| Only from this machine | The connection must come from a loopback address. |
| Only under a local name | The host in the address must be `localhost`, a name that ends in `.localhost`, or a loopback IP address. This stops a website that points its own name at your machine (DNS rebinding) from reading the feed through your browser. |
| Other websites cannot read the feed | A feed request that the browser marks as coming from elsewhere is refused: its `Origin` is not the dashboard's own, or its `Sec-Fetch-Site` is neither `same-origin` nor `none`. Without this, an app whose CORS policy allows every origin would let any website read the feed. It stays on with both options below. A link to the page from another site still works. |
| Everyone else gets an empty 404 | As if nothing were there. |
| Read-only | Two `GET` endpoints. Nothing can be changed, cleared or replayed. |
| Nothing leaves the machine | The page is one response with its script and styles inside. It loads nothing from the internet, and its content security policy allows only that script, those styles and its own feed. |

Two options in `SemdisDashboardOptions` loosen this. Both are off by default.

### AllowOutsideDevelopment

Maps the dashboard in every environment. The two local checks still apply.

> **Warning:** behind a reverse proxy on the same machine, every visitor looks local. The connection comes from the proxy, and many proxies also change the host name to `localhost`. The local checks then protect nothing, so always add `RequireAuthorization()`.

```csharp
builder.Services.AddSemdisDashboard(options => options.AllowOutsideDevelopment = true);

// after UseAuthentication() and UseAuthorization()
app.MapSemdisDashboard().RequireAuthorization("operators");
```

`"operators"` stands for a policy of your own. `RequireAuthorization()` without a name lets in anyone who is signed in, which in a public app can be any customer.

To look at a server without opening it to the network, an SSH tunnel is enough: the request then arrives from the server itself, under the name `localhost`.

### AllowRemoteRequests

Turns off the two local checks (this machine, local name), so any machine and any host name can read the page and the feed. Scripts on other websites are still refused. You need it, for example, when the app runs in a container and your browser does not.

> **Warning:** anyone who can reach the app can now read the dashboard, and behind a reverse proxy that can be everyone. Always add `RequireAuthorization()`.

```csharp
builder.Services.AddSemdisDashboard(options => options.AllowRemoteRequests = true);

// after UseAuthentication() and UseAuthorization()
app.MapSemdisDashboard().RequireAuthorization("operators");
```

It does not map the dashboard outside Development. For that you need both options.

For a rule of your own, derive from `DashboardRequestHandler`, override `IsAllowed` (it decides for the page and the feed; the check for other websites comes on top), and register it as `IDashboardRequestHandler` before `AddSemdisDashboard()`.

## The feed

`GET /semdis/feed` returns every current value as JSON. The page has no other source, so your own script or test can read the same numbers.

```json
{
  "schema": 1,
  "instance": { "id": "0f9c…", "startedAt": "2026-12-22T09:00:00Z", "semdisVersion": "0.1.0-preview.3.7", "runtime": ".NET 10.0.3", "architecture": "Arm64" },
  "at": "2026-12-22T09:05:00Z",
  "droppedSeries": 0,
  "process": { "heapBytes": 24117248, "workingSetBytes": 118489088 },
  "metrics": [
    { "name": "semdis.cache.lookups", "kind": "counter", "unit": "{lookup}",
      "series": [ { "tags": { "semdis.cache.name": "faq", "semdis.stage": "exact", "semdis.result": "hit" }, "value": 812 } ] },
    { "name": "semdis.cache.write.duration", "kind": "histogram", "unit": "s",
      "series": [ { "tags": { "semdis.cache.name": "faq", "semdis.result": "stored" }, "count": 3, "sum": 0.00004, "bounds": [0.00001, 0.000025], "counts": [1, 2, 0] } ] }
  ]
}
```

*The values are made up, and the bucket list is shortened.*

| Field | Rule |
|---|---|
| `schema` | Goes up only for a breaking change. A new field is not one, so ignore fields you do not know. |
| `instance.id` | New for every start. When it changes, the totals began again from zero. |
| `instance.startedAt` | When the dashboard started counting, not when the process started. |
| `droppedSeries` | How many different series and instruments were left out: there was no room (see [limits](#limits)), or an instrument has the name of another one but a different kind, unit or buckets. It stops at 10,000. |
| `kind` | `counter`, `updowncounter`, `gauge` or `histogram`. |
| `unit` | The instrument's unit, or `null` if it has none. |
| `tags` | Values are always strings. Numbers are written the same way in every culture, and booleans are `"true"` or `"false"`. |
| `value` | For a counter, the total since `startedAt`. For a rate, subtract two readings. |
| `count`, `sum`, `bounds`, `counts` | Histograms only, also totals. `bounds` are upper limits, and a value equal to a limit belongs to that bucket. `counts` has one more number than `bounds`, for everything above the last. |

Two rules that matter when you read it:

- **A gauge that is no longer reported disappears.** Gauges are read again for each request, so a missing series means "no value now", not zero.
- **An instrument with no series yet has an empty list.** Its presence says that it exists, not that something happened.

## Add a panel

A new instrument on the `Semdis` meter needs no change here: it shows up in the feed and in the Metrics view.

To give it a panel on Overview, add one entry to the `PANELS` list in `src/Semdis.Dashboard/Page/dashboard.js`. The page has no framework and no build step. It is embedded in the assembly, so rebuild to see the change.

```js
{
  id: 'removals', kind: 'chart', title: 'Removals per second', format: rate,
  empty: () => 'Nothing was removed in this time window.',
  lines: (q) => [{ name: 'Removed', style: 1, values: activity(q, q.pick(REMOVALS)) }],
},
```

| Kind | Draws | Gives |
|---|---|---|
| `tile` | A number at the top | `read(q)` |
| `chart` | Lines over time | `lines(q)`, and optionally `limit(q)` |
| `breakdown` | Counts by name | `rows(q)` |

`q.pick(name, tags)` finds the series of an instrument for the chosen cache. `when(q)` is optional and hides the panel until it has something to say. The comment above the list describes every field. Put feed text on the page only as text, never as HTML: tag values can come from anywhere in your app.

## How it works

| Part | What it does | Source |
|---|---|---|
| `IMetricsCollector` (`MetricsCollector`) | Listens to the meter, keeps the current value of every series and writes the feed. It knows no instrument by name. | `src/Semdis.Dashboard/Collection/MetricsCollector.cs` |
| `IDashboardRequestHandler` (`DashboardRequestHandler`) | Checks who asks, then answers with the page or the feed. | `src/Semdis.Dashboard/Hosting/DashboardRequestHandler.cs` |
| `MapSemdisDashboard` | Maps both endpoints and starts the collector. | `src/Semdis.Dashboard/Hosting/SemdisDashboardEndpointRouteBuilderExtensions.cs` |
| The page | HTML, CSS and script, put together when the app starts. | `src/Semdis.Dashboard/Page/` |

Both services are registered with `TryAdd`, so your own registration before `AddSemdisDashboard()` wins. The package references `Semdis` and the ASP.NET Core shared framework, and no other Semdis package references it, so an app without the dashboard never loads ASP.NET Core because of it.

The two endpoints stay out of your OpenAPI description and out of your app's HTTP metrics, which a page that asks every two seconds would distort. They also opt out of your app's output cache, which ignores the `no-store` header and could replay a local answer to another machine. Request logs and traces that you configure still see them.

What metrics and the dashboard cost per lookup is in [benchmarks](../../engineering/benchmarks.md#metrics-overhead).

### Log events

Category `Semdis.Dashboard`. Ids 3001 to 3099 are reserved.

| Id | Level | Meaning |
|---|---|---|
| 3001 | Warning | Not mapped, because the environment is not Development |
| 3002 | Information | Mapped, and where |
| 3003 | Debug | A gauge on the meter threw. The other metrics are still shown |

## Limits

- **One process, no history.** Each instance of your app shows only itself. Totals are lost when it stops, and the charts live in the browser tab.
- **2,000 series** over at most 500 instruments. Anything beyond that is dropped and counted, and the page says so. Only numbers and tag text are held, so memory does not grow with traffic.
- **The meter belongs to the process.** Two apps hosted in one process, as in some integration tests, see each other's numbers.
- **Size and entries** come only from stores that track their own size, like the in-memory one. The PostgreSQL store does not.
- **Metrics only.** Traces and logs are not shown.
- **Only caches built through dependency injection** are measured automatically. Wrap others by hand, see [cache metrics](../telemetry/README.md#turn-cache-metrics-on).

## Troubleshooting

### The page does not open

| What you see | Why | What to do |
|---|---|---|
| "SimilarityThreshold is required" at startup | A cache has no threshold. There is no default, with or without the dashboard | Set `Semdis:Caches:{name}:SimilarityThreshold`, or use `Configure` as in [the example](#try-it-from-an-empty-folder) |
| "the embedding model id is unknown" or "the embedding dimensions are unknown" at startup | The embedding generator does not report them | Set `ModelId` and `Dimensions` under `Semdis:Caches:{name}:Embedding` |
| "Call services.AddSemdisDashboard() before MapSemdisDashboard()." at startup | The services are missing | Add `AddSemdisDashboard()` |
| 404, and warning 3001 in the log | The environment is not Development | Set `ASPNETCORE_ENVIRONMENT=Development`, or see [AllowOutsideDevelopment](#allowoutsidedevelopment) |
| 404, and event 3002 in the log | The request is not local: another machine, a container, a custom host name or a Unix socket | Open it as `localhost` on the same machine, or see [AllowRemoteRequests](#allowremoterequests) |
| The page opens but a script of yours gets a 404 from the feed | The script runs on another website or port, so the browser marks its request as coming from elsewhere | Read the feed from a program that is not a web page, such as `curl` or a test |
| A sign-in page, 401 or 403 | Your app asks for authorization on this endpoint | Sign in with an account the policy accepts |

### What the page says

| Message | What it means | What to do |
|---|---|---|
| **No cache yet** | No cache has reported anything. A cache with the in-memory store appears as soon as it is built, which a host does at startup. Others appear after their first use | Check that the app registers a cache with `AddCache`, then send it a request |
| **Nothing from this cache yet** | The address names a cache that has not reported since the start | Check the name, or choose **Show all caches** |
| **No traffic yet** | The cache exists but nobody has asked it anything | Send your app a request |
| **Calls are failing** | The store throws before a lookup can run, as when a database is down | Look at **Errors by operation** on the same page, and at the log of your app |
| **Not available for this store** | The store does not track its own size | Nothing: this is normal for PostgreSQL |
| **Can't read the feed** | The app stopped, sits at a breakpoint, did not answer within 5 seconds, or answered with something else, such as a sign-in page. The old numbers stay, marked as stale | The page keeps trying, waiting longer each time, up to 30 seconds. **Try now** asks at once |
| **The app restarted** | The feed has a new `instance.id`, so the charts started again | Nothing |
| **N series or instruments missing** | More than 2,000 series or 500 instruments, so some numbers are too low or not there | Look in Metrics for a tag with too many different values, often a custom bypass reason or a cache name made at run time, or for instrument names made at run time |
| **This page is out of date** | The app now sends a newer feed version than the open page can read | Reload |

If chat requests show up but lookups do not, the cache was not built by the container, or a custom `ICacheComposer` does not apply [store decorators](../hosting-and-di/README.md#store-decorators).

## Related

- [Telemetry](../telemetry/README.md): every instrument, its tags and its rules
- [Configuration](../configuration/README.md#semdisdashboardoptions): the options
- [Privacy and data isolation](../../guides/privacy-and-isolation.md)
- [ADR 0016: cache metrics as an opt-in store decorator](../../decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md)
- [ADR 0017: dashboard safety defaults](../../decisions/0017-dashboard-safety-defaults.md)
- [Components index](../README.md)
