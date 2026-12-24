# Components

**What this is:** an index of the parts of Semdis. Each part has its own folder with a page that says what it is, why it exists, how it works and where the code lives. Read this page first to find the right folder, then follow the link.

Semdis ships as twelve runtime NuGet packages, plus `Semdis.Testing`, a test kit for store providers (see [the store conformance kit](../engineering/testing.md#the-store-conformance-kit)). Each package maps to one or more of the components below. The dependency direction is one way, as set by the project references: `Semdis.InMemory` depends on `Semdis.Abstractions`; `Semdis` depends on `Semdis.Abstractions` and `Semdis.InMemory`; `Semdis.Extensions.AI` depends on `Semdis`; each `Semdis.Storage.*` package depends only on `Semdis.Abstractions` (and its database driver); `Semdis.Dashboard` depends on `Semdis` (and ASP.NET Core). Nothing depends on `Semdis.Extensions.AI`, a `Semdis.Storage.*` package or `Semdis.Dashboard` except your application.

| Package | Folder | Component page |
|---|---|---|
| `Semdis.Abstractions` | `src/Semdis.Abstractions/` | [abstractions](abstractions/README.md) |
| `Semdis.InMemory` | `src/Semdis.InMemory/` | [cache-engine](cache-engine/README.md) |
| `Semdis` | `src/Semdis/` | [hosting-and-di](hosting-and-di/README.md), [configuration](configuration/README.md) and the cache metrics in [telemetry](telemetry/README.md#cache-metrics) |
| `Semdis.Extensions.AI` | `src/Semdis.Extensions.AI/` | [chat-middleware](chat-middleware/README.md) and [telemetry](telemetry/README.md) |
| `Semdis.Storage.PostgreSql` | `src/Semdis.Storage.PostgreSql/` | [PostgreSQL with pgvector](../extending/storage-providers.md#postgresql-with-pgvector) (a store provider, documented with the provider guide) |
| `Semdis.Storage.CosmosDb`, `.DynamoDb`, `.Qdrant`, `.Redis`, `.MongoDb`, `.Sqlite` | `src/Semdis.Storage.<Db>/` | [the database stores](../extending/storage-providers.md#the-stores-built-on-semdisstorebase) |
| `Semdis.Dashboard` | `src/Semdis.Dashboard/` | [dashboard](dashboard/README.md) |

## The seven components

### Abstractions

The contracts. Interfaces such as `ISemdisCache`, `ISemdisScopedCache`, `ISemdisStore`, `IEmbedder`, `IEvictionPolicy` and `IVectorIndexFactory`, plus the shared value types (scopes, results, entries). It depends on no other Semdis package, so any storage provider or server can reference it without pulling in the engine. This is the part future database providers will implement against. See [abstractions](abstractions/README.md).

### Cache engine

`Semdis.InMemory` is the one engine that exists today: an in-memory store with exact lookup, a flat vector index for semantic lookup, expiry, eviction and size limits. Its internals are frozen until a redesign by the owner, so the page describes how it behaves, not how to change it. See [cache-engine](cache-engine/README.md).

### Hosting and DI

The `Semdis` package. It turns the contracts and the engine into something you can use from `Program.cs`: `AddSemdis`, named caches, the builders, options layering, the composer that assembles a cache, and the embedder resolver. This is where you plug in your own embedder, normalizer, eviction policy and other parts. See [hosting-and-di](hosting-and-di/README.md).

### Configuration

Every option, its type, its default (taken from the constants files) and its valid range, for the cache, the embedding settings, the limits, the in-memory store and the chat middleware. Also a full `appsettings.json` example and the reason constants live in one file per package. See [configuration](configuration/README.md).

### Chat middleware

`Semdis.Extensions.AI` adds a cache layer to `IChatClient` from Microsoft.Extensions.AI. Today it runs in **Observe** mode: it measures what a cache would have saved and never returns a cached answer. See [chat-middleware](chat-middleware/README.md).

### Telemetry

The metrics every cache emits once `AddMetrics()` is on, the metrics, activity tags and log events of the chat middleware, and how to subscribe to them. See [telemetry](telemetry/README.md).

### Dashboard

`Semdis.Dashboard` adds a local, read-only page to an ASP.NET Core app that shows those metrics live: hit rate, lookup time, size, errors and chat outcomes. By default it answers only in Development and only on your own machine. See [dashboard](dashboard/README.md).

> **PLANNED - not built yet:** more components are expected, for example a SQL Server store and a standalone Semdis server. They will get their own folders here when they exist. See the [extending](../extending/README.md) section for the plans.

## How the components fit together

1. Your code calls `AddSemdis(...)` and `AddCache("name")` (hosting-and-di).
2. Options for each cache are layered from `appsettings.json` and code (configuration).
3. On first use, the composer builds an `InMemoryStore` from the engine and wraps it in a `SemdisCache` with an embedder (hosting-and-di, cache-engine).
4. Your code, or the chat middleware, asks the cache for answers through the contracts in abstractions.
5. The cache (with `AddMetrics()`) and the middleware report what happened through telemetry, which the dashboard or your own monitoring reads.

For the step-by-step runtime story see the [code flow](../code-flow/README.md) section.

## Related

- [Docs home](../README.md)
- [Overview](../overview/README.md)
- [Code flow](../code-flow/README.md)
- [Extending Semdis](../extending/README.md)
- [Engineering rules](../engineering/README.md)
- [Decisions](../decisions/README.md)
