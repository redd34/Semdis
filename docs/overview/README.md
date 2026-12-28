# Overview: what Semdis is and how the repo fits together

**What this is:** the first page to read. It explains what a semantic cache is in plain words, what Semdis does, the runtime packages (plus the `Semdis.Testing` test kit) and how they depend on each other, where things live in the repository, and the few entry points you will actually call. Read it before any other section. For a visual version of the folder tour, open [codebase.html](codebase.html). For word definitions, see the [glossary](glossary.md).

## What Semdis is

Semdis is short for **SEMantic DIctionary Server**. It is a .NET 10 / C# 14 library that remembers answers to questions and returns a stored answer when a new question means the same thing as an old one. It is open source (MIT) and written by Saurav Lall.

Today Semdis is a library you reference from your own app. It keeps everything in memory, inside your process. It is not a server, and it does not talk to a database. Those are planned (see [What exists and what is planned](#what-exists-and-what-is-planned)).

> **Status:** early development. The public API is entirely in `PublicAPI.Unshipped.txt` (the `Shipped` files are empty), so nothing has been released yet. See `src/Semdis/PublicAPI.Unshipped.txt`.

## Semantic caching in plain words

A normal cache needs the exact same key. If you cache the answer to `"How do I return an item?"`, the question `"how can i return an item"` is a miss, and you pay for another model call.

A semantic cache adds a second chance. Every question is turned into a list of numbers called an **embedding** (a vector) by an embedding model. Questions with similar meaning have vectors that point in similar directions. Semdis compares the new vector to the stored ones with **cosine similarity** (a score up to 1). If the best score reaches your **threshold**, the stored answer is returned.

Semdis does this in two steps, cheapest first:

1. **Exact match.** Compare the cleaned-up question text with stored questions. No embedding is needed, so this is fast and free.
2. **Semantic match.** Only if step 1 misses, embed the question once and look for a similar stored question.

Why this matters: embedding calls and model calls cost time and money. Every hit saves a model call. But a wrong hit gives a user a wrong answer, so Semdis is strict about **scope** (see below).

### A worked example

Imagine a support bot with the threshold set to 0.9. The numbers below are made up to show the idea, they are not output from the code.

| # | Question | What happens |
|---|---|---|
| 1 | `How do I return an item?` | Miss. The model is called, the answer is stored with the question's vector. |
| 2 | `How do I return an item?` | Exact hit. No embedding, no model call. |
| 3 | `how can i return an item` | Exact miss, then the question is embedded. Suppose the best score is 0.94, which is at or above 0.9: semantic hit, stored answer returned. |
| 4 | `What is your refund deadline?` | Exact miss, embedded. Suppose the best score is 0.61, below 0.9: miss. The model is called and this answer is stored too. |
| 5 | Same question as 2, but for a different customer (another tenant) | Miss. Entries are separated by scope, so the first customer's answer is never shown. |

![One picture of a cache lookup: exact lookup, embed, similar lookup, then call the model and store on a miss](../assets/images/overview/request-at-a-glance.svg)

*Figure 1. A lookup at a glance. The numbers match the steps in [How a lookup works](#how-a-lookup-works). Source for the flow: `src/Semdis/SemdisScopedCache.cs`.*

### Scope: why Semdis never guesses

A **scope** says who may see an entry. `SemdisScope` has four required strings: `TenantId`, `AuthorizationScope`, `KnowledgeRevision` and `RequestContext` (see `src/Semdis.Abstractions/Scoping/SemdisScope.cs`). When a scope handle is created, Semdis adds the embedding model name and size to make a `CacheScope`, and every lookup stays inside that one scope. There is no default tenant and no default threshold: you always choose both. This prevents the worst cache bug in multi-user apps, which is leaking one user's answer to another.

## The packages (and a test kit)

| Package | Role | Depends on | Folder |
|---|---|---|---|
| `Semdis.Abstractions` | The contracts: interfaces, scopes, entries, results, base classes for extension points, and the helpers every store shares (question normalizer, `EmbeddingValidator`). | `System.Numerics.Tensors` (no other Semdis package) | `src/Semdis.Abstractions/` |
| `Semdis.InMemory` | The engine: `InMemoryStore` plus its default parts (normalizer, vector index, eviction, size estimator). | Abstractions, `System.Numerics.Tensors` | `src/Semdis.InMemory/` |
| `Semdis` | The easy front door: `SemdisCache`, `AddSemdis`, builders, options, embedder lookup. Most apps reference this one. | Abstractions, InMemory, Microsoft.Extensions.* | `src/Semdis/` |
| `Semdis.Extensions.AI` | Middleware for `IChatClient` from Microsoft.Extensions.AI: `UseSemdis`, request fingerprint, bypass rules, telemetry. | Semdis (and so the other two) | `src/Semdis.Extensions.AI/` |
| `Semdis.Storage.PostgreSql` | A store provider: `PgVectorStoreFactory` puts a cache on PostgreSQL with pgvector, durable and shared by every process. Optional; select it with `UseStore`. See [PostgreSQL with pgvector](../extending/storage-providers.md#postgresql-with-pgvector). | Abstractions, Npgsql | `src/Semdis.Storage.PostgreSql/` |
| `Semdis.Storage.CosmosDb`, `.DynamoDb`, `.Qdrant`, `.Redis`, `.MongoDb`, `.Sqlite` | Store providers, one for each database, built on `SemdisStoreBase`. Optional; select one with `UseStore`. See [storage providers](../extending/storage-providers.md#the-stores-built-on-semdisstorebase). | Abstractions, the database's driver | `src/Semdis.Storage.<Db>/` |
| `Semdis.Dashboard` | A local, read-only page that shows hit rate, lookup time, size and errors of the caches in an ASP.NET Core app. Optional, for debugging. See [dashboard](../components/dashboard/README.md). | Semdis, ASP.NET Core | `src/Semdis.Dashboard/` |

`Semdis.Testing` is not a runtime package. It is the store conformance kit: provider authors derive from it in their own test project to check a store against the `ISemdisStore` contract (see [the store conformance kit](../engineering/testing.md#the-store-conformance-kit)). It references only `Semdis.Abstractions`, and no runtime package references it.

These references come from the `.csproj` files in each folder. The direction is enforced by tests in `tests/Semdis.Architecture.Tests/ArchitectureRulesTests.cs`: Abstractions depends on no other Semdis assembly, InMemory and every Storage package depend only on Abstractions, Semdis does not depend on Extensions.AI, and nothing depends on Dashboard.

![Four packages stacked, each pointing to the package it references, with the NuGet packages they use and a box for store providers](../assets/images/overview/package-dependencies.svg)

*Figure 2. Package dependencies. Arrows point at what a package depends on. The box on the right stands for the seven `Semdis.Storage.*` store providers.*

### Why the layers look like this

![Layered view: application, Extensions.AI, Semdis, InMemory next to the store providers, Abstractions at the bottom](../assets/images/overview/layers.svg)

*Figure 3. The layers. Everything depends downward on Abstractions.*

- **Abstractions depends on no other Semdis package, on purpose.** A store provider needs only the contracts, not the in-memory engine. Keeping the contracts in their own package makes that possible: `Semdis.Storage.PostgreSql` references `Semdis.Abstractions` and Npgsql, nothing else.
- **InMemory knows only the contracts.** It implements the asynchronous `ISemdisStore`. Nothing above it reaches into its internals.
- **Semdis wires parts together.** It builds a `SemdisCache` from one store and one embedder. `CacheComposer` asks an `ISemdisStoreFactory` for the store, and the default factory builds an `InMemoryStore`, so another store plugs in with `UseStore(...)` (see [storage providers](../extending/storage-providers.md)). `Semdis` references `Semdis.InMemory` for that default; an application with only database stores can [leave it out](../components/hosting-and-di/README.md#leave-out-the-in-memory-engine).
- **Extensions.AI sits on top.** The chat middleware only needs the cache, so it depends on Semdis and nothing depends on it.
- **Dashboard stands beside it.** It reads the `Semdis` meter, not the packages that write to it, so it works with any store and with or without the chat middleware. It is its own package because it brings ASP.NET Core, which an app that only caches should not have to load. It is not in the figures.

## How a lookup works

This follows `GetOrCreateAsync` in `src/Semdis/SemdisScopedCache.cs`. The numbers match Figure 1.

1. **Question arrives** on a scope handle. The handle first reads the scope's version token, before any other store call (a version you pass in `CacheEntryOptions.ExpectedScopeVersion` is used as it is). Why: if the scope is invalidated while the model is thinking, the late answer must not be stored.
2. **Exact lookup** (`ISemdisStore.FindExactAsync`). Text is compared after cleaning (trim, collapse whitespace, Unicode normalization; text on several lines keeps its line breaks and indentation). A hit returns at once with no embedding.
3. **Embed** (`IEmbedder.EmbedAsync`). Only after an exact miss, and only once.
4. **Similar lookup** (`ISemdisStore.FindSimilarAsync`). Best cosine score in the same scope; a hit needs the score to be at or above the threshold.
5. **On a miss**, your factory function produces the answer, and Semdis stores it with the same vector (no second embedding). Once the factory returns, you always get its answer: a failed or cancelled write only means it is not cached.

If the store or the embedder fails in steps 1 to 4, Semdis goes straight to your factory and stores nothing. See [when the cache fails](../components/hosting-and-di/README.md#when-the-cache-fails).

`GetAsync` runs steps 2 to 4 only; `SetAsync` embeds and stores. The deeper walk-through lives in the [code flow section](../code-flow/README.md).

## Repository map

```text
Semdis.slnx                     solution file
global.json                     pins the .NET SDK (10.0.103, rolls forward to latest patch)
Directory.Build.props           shared build settings: net10.0, warnings are errors
Directory.Packages.props        central NuGet package versions
BannedSymbols*.txt              APIs the build forbids (DateTime.Now, Thread.Sleep, ...)
stryker-config.json             mutation testing settings
.config/dotnet-tools.json       local dotnet tools (roslynator, stryker, jb, reportgenerator)
eng/lint.sh, eng/lint.ps1       one-command lint and quality scripts
.github/workflows/              ci.yml, codeql.yml, deep-quality.yml, pages.yml, release.yml
src/
  Semdis.Abstractions/          contracts
  Semdis.InMemory/              in-memory engine
  Semdis/                       facade, DI, composition, embeddings
  Semdis.Extensions.AI/         IChatClient middleware
  Semdis.Storage.PostgreSql/    PostgreSQL store with pgvector
  Semdis.Storage.<Db>/          CosmosDb, DynamoDb, MongoDb, Qdrant, Redis and Sqlite stores
  Semdis.Dashboard/             local dashboard for ASP.NET Core apps
  Semdis.Testing/               store conformance kit
tests/
  Semdis.InMemory.Tests/        engine tests
  Semdis.Tests/                 facade, DI and options tests
  Semdis.Extensions.AI.Tests/   middleware tests (fakes only, no network)
  Semdis.Storage.PostgreSql.Tests/  PostgreSQL store tests
  Semdis.Storage.<Db>.Tests/    tests of the other database stores
  Semdis.Dashboard.Tests/       dashboard tests
  Semdis.Testing.Tests/         tests of the conformance kit
  Semdis.NoInMemory.Tests/      an app without the in-memory engine
  Semdis.Architecture.Tests/    rules about structure and dependencies
samples/Semdis.Sample/          runnable example, with a chat client that answers from the cache (no API key)
samples/Semdis.DashboardSample/  web app with made-up traffic that shows the dashboard
docs/                           this documentation
site/                           the project page
```

Each package has the same set of folders where it applies:

| Folder | What goes there |
|---|---|
| `Interfaces/` | Every public interface of the package, in the `...Interfaces` namespace |
| `Constants/` | One `<X>Constants.cs` with every constant and default of the package |
| other folders (`Caching/`, `Results/`, `Scoping/`, ...) | Concrete types grouped by topic |

For a per-package folder tour and a "where do I find X" table, see [codebase.html](codebase.html).

## Namespaces follow folders

A type's namespace is the assembly name plus the folder path. So `src/Semdis.Abstractions/Scoping/SemdisScope.cs` declares `namespace Semdis.Abstractions.Scoping;`. This is checked by `.editorconfig` (`dotnet_style_namespace_match_folder = true`), `.globalconfig` (rule `IDE0130` is an error) and the structure tests in `tests/Semdis.Architecture.Tests/StructureRulesTests.cs`.

Why: if you can see a type, you can guess its folder, and the other way round. There is no giant `Semdis` namespace holding everything.

There are eight deliberate exceptions. They are extension methods placed in Microsoft namespaces so they show up with the usual `using` lines:

| Method | Namespace | File |
|---|---|---|
| `AddSemdis` | `Microsoft.Extensions.DependencyInjection` | `src/Semdis/DependencyInjection/SemdisServiceCollectionExtensions.cs` |
| `AddMetrics` | `Microsoft.Extensions.DependencyInjection` | `src/Semdis/DependencyInjection/SemdisMetricsBuilderExtensions.cs` |
| `AddSweeper` | `Microsoft.Extensions.DependencyInjection` | `src/Semdis/DependencyInjection/SemdisSweeperBuilderExtensions.cs` |
| `AddCircuitBreaker` | `Microsoft.Extensions.DependencyInjection` | `src/Semdis/DependencyInjection/SemdisCircuitBreakerBuilderExtensions.cs` |
| `AddSemdisChat`, `AddSemdisOutcomeObserver<T>` | `Microsoft.Extensions.DependencyInjection` | `src/Semdis.Extensions.AI/SemdisChatServiceCollectionExtensions.cs` |
| `UseSemdis` | `Microsoft.Extensions.AI` | `src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs` |
| `AddSemdisDashboard` | `Microsoft.Extensions.DependencyInjection` | `src/Semdis.Dashboard/Hosting/SemdisDashboardServiceCollectionExtensions.cs` |
| `MapSemdisDashboard` | `Microsoft.AspNetCore.Builder` | `src/Semdis.Dashboard/Hosting/SemdisDashboardEndpointRouteBuilderExtensions.cs` |

## Engineering rules in one list

These are project rules. The full version lives in the [engineering section](../engineering/README.md).

- Namespaces follow folders.
- One `Constants/<X>Constants.cs` per package holds all constants and defaults.
- Public types are used through interfaces, and those interfaces live in each package's `Interfaces/` folder.
- Extension points come with an abstract `<Concept>Base` template class (for example `QuestionNormalizerBase`, `EvictionPolicyBase`).
- `sealed` is only for value-like and result types, exceptions, equality records, and the internal engine bookkeeping types on an allowlist (enforced in `tests/Semdis.Architecture.Tests/StructureRulesTests.cs`).
- `internal` is only for bookkeeping in the engine and the dashboard's collector, the constants classes and the `LoggerMessage` holders.
- The engine in `Semdis.InMemory` changes in small steps, each with tests and measurements ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)).

## Key entry points

Small snippets. Each one compiles against the current API (they match `README.md` at the repo root and `samples/Semdis.Sample/Program.cs`).

### 1. With dependency injection

```csharp
using System;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(myEmbeddingGenerator);

services.AddSemdis()
    .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(6))
    .AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
```

`AddSemdis` is in `src/Semdis/DependencyInjection/SemdisServiceCollectionExtensions.cs`. Named caches are registered as keyed services of `ISemdisCache`.

> **Embedding model id and dimensions are required.** The generator must report them through `EmbeddingGeneratorMetadata`. If it does not, set `Embedding:ModelId` and `Embedding:Dimensions` (`SemdisEmbeddingOptions`). Without them the cache fails at startup with "the embedding model id is unknown" or "the embedding dimensions are unknown" (`src/Semdis/Embeddings/EmbedderResolver.cs`). The sample generator reports both (`samples/Semdis.Sample/SampleGenerator.cs`).

### 2. Using a cache through a scope handle

```csharp
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

ISemdisCache faq = serviceProvider.GetRequiredKeyedService<ISemdisCache>("faq");

ISemdisScopedCache cache = faq.ForScope(new SemdisScope
{
    TenantId = "contoso",
    AuthorizationScope = "public",
    KnowledgeRevision = "kb-1",
    RequestContext = "demo",
});

CacheLookupResult result = await cache.GetAsync("how do i return an item");
// result.IsHit, result.MatchKind (None, Exact, Semantic), result.Similarity
```

`ISemdisCache` is in `src/Semdis.Abstractions/Interfaces/ISemdisCache.cs`; the handle is `ISemdisScopedCache`. The handle also has `SetAsync`, `SetManyAsync`, `GetOrCreateAsync`, `RemoveAsync`, `RemoveByTagAsync` and `InvalidateScopeAsync`.

### 3. Without dependency injection

```csharp
using Semdis;
using Semdis.Abstractions.Interfaces;

ISemdisCache cache = SemdisCache.Create(myEmbeddingGenerator, threshold: 0.9f);
```

`SemdisCache.Create` is in `src/Semdis/SemdisCache.Create.cs`. A second overload takes a name and a builder action. The same rule applies: the generator must report a model id and dimensions.

### 4. The engine directly

```csharp
using System;
using Semdis.InMemory;

var store = new InMemoryStore(new InMemoryStoreOptions
{
    SimilarityThreshold = 0.9f,
    TimeToLive = TimeSpan.FromHours(24),
    MaxEntries = 10_000,
});
```

`InMemoryStore` has its own synchronous, span-based methods and also implements the asynchronous `ISemdisStore` (`ReadOnlyMemory<float>`, a `CancellationToken` on every call; you supply the embedding). `SimilarityThreshold` has no default and must be above 0 and at most 1. See `src/Semdis.InMemory/InMemoryStoreOptions.cs`.

### 5. Chat middleware

This snippet uses the `"faq"` cache registered in snippet 1 (`AddSemdis().AddCache("faq", ...)`).

```csharp
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat
    .UseScopeResolver<HttpScopeResolver>());   // you write the resolver
services.AddChatClient(sp => openAiChatClient)
    .ConfigureOptions(o => o.Temperature ??= 0.0f)
    .UseSemdis("faq");
```

`UseSemdis` is in `src/Semdis.Extensions.AI/SemdisChatClientBuilderExtensions.cs`. A scope resolver is required: there is no default, and `UseSemdis` throws without one. Mode is `Observe` by default: the provider is always called exactly once and the cache never changes an answer. You can opt in to `Serve` mode, which returns a cached answer on a verified hit. See the [chat middleware component](../components/chat-middleware/README.md).

## What exists and what is planned

| Area | Today | Planned |
|---|---|---|
| Storage | `InMemoryStore` (data lives in the process and is lost on restart) and database stores for PostgreSQL, Azure Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite (`Semdis.Storage.*`) | A SQL Server store |
| Vector search | `FlatVectorIndex`, an exact brute-force scan, and the opt-in `TwoStepVectorIndex`, faster with the same answers; `HnswVectorIndex`, opt-in and approximate, for very large scopes | IVF |
| Match quality | Exact plus cosine similarity; an optional `IMatchGuard` veto exists but no default guard ships | Hybrid lexical guard and sparse matching |
| Seeing what happens | Metrics for every cache with `AddMetrics()`, chat metrics, traces and logs, and a [local dashboard](../components/dashboard/README.md) | A count of evicted entries |
| Deployment | A library inside your app | A standalone, dockerized Semdis server that exposes the cache over the network |
| Chat middleware | `Bypass`, `Observe` and `Serve` modes (Serve includes streaming replay and an optional hit verifier) | A per-hit staleness policy and token-savings metrics for served hits |

> **PLANNED - not built yet:** everything in the right-hand column. There is no SQL Server store, no other vector index, no server and no Dockerfile in the repository. `ISemdisStore` and `IVectorIndexFactory` are the seams these will plug into. See the [extending section](../extending/README.md).

## Where to go next

- New to the code: [codebase.html](codebase.html), then the [code flow](../code-flow/index.html).
- Want a word explained: [glossary](glossary.md).
- Want to add a store, index or policy: [extending](../extending/README.md).

## Related

- [Codebase tour (HTML)](codebase.html)
- [Glossary](glossary.md)
- [Code flow](../code-flow/README.md)
- [Components](../components/README.md)
- [Extending Semdis](../extending/README.md)
- [Engineering rules](../engineering/README.md)
- [Decisions](../decisions/README.md)
