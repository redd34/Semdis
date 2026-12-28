# Servers and hosting

**What this is:** the design guide for running Semdis as a standalone network service (for example in a Docker container) and for a client library that talks to it. Read it before you start a server project, or when you need to know what the current code can and cannot do for a remote cache.

> **PLANNED - not built yet:** there is no server in the repo. No server project, no Dockerfile, no wire contract, no authentication and no client library exist today. This page is a design sketch. Every API name that is not already in the source is marked as pseudocode and is **not decided**.

## Why a server

- **Share one cache** between many app instances or services, so one user's question warms the cache for everyone.
- **One place for the expensive parts**: the embedding model, the vector store and eviction.
- **Other languages** can use Semdis over HTTP or gRPC.
- **Operations**: one thing to scale, monitor and secure instead of a cache inside every process.

The cost is a network hop per lookup, so the server only pays off when hit rates are good and the saved model calls are expensive.

![Planned architecture of a standalone Semdis server](../assets/images/extending/server-architecture.svg)

*Figure 1. Numbered steps match the list below. Dashed coral parts do not exist yet. Solid parts exist today.*

1. **Client library** (PLANNED). Implements `ISemdisCache` and `ISemdisScopedCache` and forwards each call over the network.
2. **Server host** (PLANNED). An ASP.NET Core app in a container. It authenticates the caller and decides the tenant, so the caller cannot choose someone else's.
3. **API layer** (PLANNED). Maps network verbs to `ISemdisScopedCache` calls.
4. **`SemdisCache`** (exists). The facade in `src/Semdis/SemdisCache.cs`, one per named cache, found through `ISemdisCacheProvider`.
5. **`ISemdisStore`** (contract exists; only `InMemoryStore` exists). For more than one server replica you need a shared database provider. See [storage providers](storage-providers.md).
6. **Embedder** (exists). The server owns the embedding model, so clients send text, not vectors.

## What the server would wrap

The public async API is `ISemdisCache` and `ISemdisScopedCache` (`src/Semdis.Abstractions/Interfaces/`). It already has Redis-style verbs:

| Interface member | Network meaning |
|---|---|
| `ISemdisCache.ForScope(SemdisScope)` | Not a call. The scope travels with each request |
| `ISemdisCache.CompactAsync()` | Admin operation |
| `ISemdisCache.RemoveTenantAsync(tenantId)` | Admin operation: delete everything of a tenant |
| `ISemdisScopedCache.GetAsync(question)` | Lookup: exact, then semantic |
| `ISemdisScopedCache.SetAsync(question, response, options)` | Store |
| `ISemdisScopedCache.SetManyAsync(seeds)` | Store many. The server embeds them in batches |
| `ISemdisScopedCache.GetOrCreateAsync(...)` | **Not expressible over the wire.** It takes a client-side delegate. The client library would compose it from get then set |
| `ISemdisScopedCache.RemoveAsync(Guid)` | Delete one entry |
| `ISemdisScopedCache.RemoveByTagAsync(tag)` | Delete by tag |
| `ISemdisScopedCache.InvalidateScopeAsync()` | Delete a whole scope |
| `ISemdisScopedCache.GetScopeVersionAsync()` | Read the stale-write token |

Types that would cross the wire: `SemdisScope` (four strings: tenant, authorization scope, knowledge revision, request context), `CachedResponse` (the text and its sources), `CacheEntryOptions` (`TimeToLive`, `Tags`, `ExpectedScopeVersion`), and the lookup result (`CacheLookupResult`: entry, `CacheMatchKind`, similarity).

Do not put `CacheEntry` itself on the wire. It carries the embedding and internal bookkeeping. A slim result type is better: entry id, question, response text, tags, expiry, match kind, similarity. Defining it is part of the work.

## Protocol options (not decided)

| Option | Good | Watch out |
|---|---|---|
| REST with JSON over HTTP | Easy for every language, easy to debug, works through proxies | Larger payloads, more per-call overhead |
| gRPC | Typed contract, streaming, compact | Harder from browsers; needs code generation |
| Redis wire protocol (RESP) | Reuses client libraries and tooling | The semantic verbs do not map to Redis commands, so clients still need a custom layer |
| In-process only (today) | Fastest, no hop | Not shared |

A reasonable plan is to define the verbs once (as a contract and DTOs), then expose REST first and gRPC if needed.

## Sketch: the client (compiles, stubs only)

The client is another implementation of the existing interfaces. This sketch compiles against the repo. Everything inside is a placeholder: the URLs and payloads are invented and are **pseudocode for the protocol**.

```csharp
using System.Net.Http.Json;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

public class RemoteSemdisCache(string name, HttpClient http) : ISemdisCache
{
    public string Name => name;

    public ISemdisScopedCache ForScope(SemdisScope scope) => new RemoteScopedCache(http, scope);

    public async ValueTask<int> CompactAsync(CancellationToken cancellationToken = default)
    {
        using var response = await http.PostAsync($"v1/caches/{name}/compact", null, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<int>(cancellationToken);
    }
}

public class RemoteScopedCache(HttpClient http, SemdisScope scope) : ISemdisScopedCache
{
    public ValueTask<long> GetScopeVersionAsync(CancellationToken cancellationToken = default)
        => throw new NotImplementedException(); // would be fetched from the server

    public ValueTask<CacheLookupResult> GetAsync(string question, CancellationToken cancellationToken = default)
        => throw new NotImplementedException(); // POST the question and scope, map the reply to CacheLookupResult
    public ValueTask<CacheEntry?> SetAsync(string question, CachedResponse response,
        CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();
    public ValueTask<CacheSeedResult> SetManyAsync(IReadOnlyCollection<CacheSeed> seeds, CancellationToken cancellationToken = default)
        => throw new NotImplementedException();
    public async ValueTask<CachedResponse> GetOrCreateAsync<TState>(string question, TState state,
        Func<TState, CancellationToken, ValueTask<CachedResponse>> factory,
        CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        var hit = await GetAsync(question, cancellationToken);
        if (hit.IsHit) { return hit.Entry.Response; }
        CachedResponse fresh = await factory(state, cancellationToken);
        await SetAsync(question, fresh, options, cancellationToken);
        return fresh;
    }
    public ValueTask<bool> RemoveAsync(Guid entryId, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public ValueTask<int> RemoveByTagAsync(string tag, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    public ValueTask<int> InvalidateScopeAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();
}
```

Two things to note:

- **`CacheEntry` can be built on a client, but it is a heavy type to ship.** Its public constructor is `(id, scope, question, response, tags, expiresAt)` (`src/Semdis.Abstractions/Results/CacheEntry.cs`), so a client no longer has to invent a canonical key or an embedding; such an entry has an empty `Embedding`. It still carries in-memory-only members (`IsReferenced`, `EstimatedBytes` and others). A slimmer public result type (for example a record of id, text and tags) would still be cleaner on the wire.
- **No single-flight across processes.** In one process, [`ShareConcurrentMisses`](../components/hosting-and-di/README.md#sharing-concurrent-misses) lets simultaneous identical `GetOrCreateAsync` calls share one model call. Ten processes can still each make one. A server could add that protection one day. It does not exist now.

### The chat middleware with a remote cache

The chat middleware (`UseSemdis(cache, ...)`) works with any `ISemdisCache`. When the cache does **not** also implement `ISemdisCacheEngine` (a remote client has no local `Store` or `Embedder`), `IChatRuntime.Engine` is null and the probe takes the degraded path: one combined deadline (exact plus embedding plus semantic) goes through the scoped cache, and admission embeds again (`DegradedAsync` in `src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs`). So the compatibility story exists today, with less precise timeouts. See [chat policies](chat-policies.md).

## Multi-tenancy and authentication

This is the part that must not be wrong.

- **Scope comes from credentials, not from the request body.** Today `SemdisScope` is trusted: whoever builds it chooses the tenant. A server must derive tenant (and usually authorization scope) from the authenticated identity and reject or overwrite whatever the client sent.
- **`RemoveAsync(Guid)` is scope-checked.** `SemdisScopedCache.RemoveAsync` calls `_store.RemoveAsync(scope, entryId, cancellationToken)` (`src/Semdis/SemdisScopedCache.cs`), so a handle built from the caller's scope cannot delete another tenant's entry. The only remove on `ISemdisStore` is this scope-checked one. A server must still never expose `InMemoryStore.Remove(Guid)`, the store-wide admin method, to clients.
- **Options for authentication** (not decided): API keys per tenant, OAuth 2 or OpenID Connect tokens, mutual TLS between services. Keep the choice behind ASP.NET Core's standard auth so it can change.
- **Per-tenant limits**: request rate, entry count and bytes. `SemdisLimitsOptions` are in-memory budgets of a whole cache. `MaxTenantShare` caps what one tenant holds of them, with the same share for every tenant.
- **Auditing and privacy**: a shared cache stores questions and answers from many users. Decide retention (TTL), deletion on request (tags such as a user id) and what logs may contain. In the chat middleware, question text is captured into outcomes, activity tags and debug logs only when `SemdisChatOptions.CaptureText` is turned on (off by default, `src/Semdis.Extensions.AI/Options/SemdisChatOptions.cs`). A server needs its own rule.
- **Knowledge revision**: tenants change documents at different times. Treat the revision as part of the scope, as the chat middleware does.

## Scaling out

One server process with the in-memory store works, but it forgets everything on restart and cannot be replicated: each replica would have its own cache and its own scope versions. Real deployments need:

1. A shared store provider ([storage providers](storage-providers.md)), with durable scope versions.
2. Sticky or shared state for anything else per-process.
3. Health and readiness endpoints, and graceful shutdown (stop taking requests, then dispose).
4. Metrics and traces for hit rate and latency. The cache has metrics with `AddMetrics()`, and the chat package has metrics, traces and logs; a server would need request metrics and traces of its own. See [components: telemetry](../components/telemetry/README.md).

## Hosting shapes

| Shape | Description | Needs |
|---|---|---|
| **Library** (today) | Semdis inside your app | Nothing extra |
| **Sidecar** | One server per app instance on localhost | Server, client. Shared store optional |
| **Shared service** | One service, many apps | Server, client, shared store, auth, per-tenant limits |

A container image would read the same `Semdis` configuration section the library reads, mapped from environment variables by ASP.NET Core configuration. This is the expected shape, not something that exists.

## What must change in the repo

| Change | Why | Where |
|---|---|---|
| New `Semdis.Server` (or similar) project | Host, endpoints, auth | New project, outside the four current packages |
| Wire contract and DTOs, a slim result type | Do not expose `CacheEntry` | Likely a new contracts package the client and server share |
| Client package implementing `ISemdisCache` | Applications call it like the local cache | New package, depends on Abstractions only |
| Scope derivation from credentials | Tenant isolation | Server |
| Shared store provider and builder hook | Scale out | See [storage providers](storage-providers.md) |
| Dockerfile and compose example | Easy start | Repo root or a new folder; none exists now |
| Architecture tests for the new packages | Keep package boundaries | `tests/Semdis.Architecture.Tests` |

The repo rules apply to new code: namespace equals folder, constants in `Constants/<X>Constants.cs`, public types behind interfaces in `Interfaces/`, abstract `<Concept>Base` classes for extension points, sealed only for value types.

## Open questions (not decided)

- Which protocol first: REST or gRPC?
- Is the embedder owned by the server only, or may clients send vectors (cheaper for clients, harder to keep honest)?
- One scope concept for chat and non-chat callers, or a separate authorization model?
- Does the server own named caches (admin API) or only read them from configuration?
- How are knowledge revisions published by tenants?

## Related

- [Extending Semdis](README.md)
- [Storage providers](storage-providers.md)
- [Chat policies](chat-policies.md)
- [Components: hosting and DI](../components/hosting-and-di/README.md)
- [Components: abstractions](../components/abstractions/README.md)
- [Code flow](../code-flow/README.md)
- [Engineering rules](../engineering/README.md)
- [Decisions](../decisions/README.md)
