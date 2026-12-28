# Roadmap

**What this is:** the order in which work is planned for Semdis. Read it to see what exists, what is being built now, and what is only an idea. Items are plans, not promises: the order and scope can change.

Status markers:

| Marker | Meaning |
|---|---|
| DONE | In `main` today. |
| IN PROGRESS | Being built now, in an open pull request or branch. |
| PLANNED | Agreed direction, not started. |
| DECISION NEEDED | An open question that must be answered first. |

## Where we are

The in-memory store, database stores for PostgreSQL, Azure Cosmos DB, DynamoDB, Qdrant, Redis, MongoDB and SQLite, the cache facade, dependency injection, the `IChatClient` middleware in Observe mode and opt-in Serve mode, cache metrics and the local dashboard are **DONE**. See the [overview](overview/README.md) and the [changelog](../CHANGELOG.md).

## This checkpoint: three tracks

| Track | What it adds | Status |
|---|---|---|
| Pluggable storage | The cache works through the store contract, so another database can replace the in-memory store. See [ADR 0011](decisions/0011-store-factory-and-capabilities.md). | DONE |
| Chat Serve mode | The chat middleware can return a cached answer (including replay for streaming), not only measure. Observe stays the default. See [ADR 0012](decisions/0012-serve-mode.md). | DONE |
| Release readiness | Versions from tags, a release workflow with NuGet trusted publishing, SourceLink checks, project files (contributing, security, stability, changelog), an offline quickstart, a privacy guide, benchmarks and this roadmap. The first preview, `0.1.0-preview.1`, is published on nuget.org (all five packages). | DONE |

## Done: async store contract

| Step | What it is | Status |
|---|---|---|
| Async store contract | `ISemdisStore` is asynchronous with cancellation, results and entries that a provider outside the repo can construct, and shared normalization and embedding checks. It ships in `0.1.0-preview.2` as a breaking change for store implementers. See [ADR 0014](decisions/0014-async-store-contract.md). What is still open for a provider is listed in [storage providers](extending/storage-providers.md#gaps-in-the-repo-today). | DONE |

This came before any database store.

## Done: metrics and dashboard

| Step | What it is | Status |
|---|---|---|
| Cache metrics | `AddMetrics()` measures every cache on any store: lookups, times, writes, removals, errors, and size where the store tracks it. See [telemetry](components/telemetry/README.md#cache-metrics) and [ADR 0016](decisions/0016-cache-metrics-as-an-opt-in-store-decorator.md). | DONE |
| Local dashboard | `Semdis.Dashboard`: a read-only page inside the app you are debugging. See [dashboard](components/dashboard/README.md) and [ADR 0017](decisions/0017-dashboard-safety-defaults.md). | DONE |

## Then: database stores

Each store is its own package that references only `Semdis.Abstractions`. See [storage providers](extending/storage-providers.md). The order:

| Order | Store | Status |
|---|---|---|
| 1 | PostgreSQL with pgvector: `Semdis.Storage.PostgreSql`, see [PostgreSQL with pgvector](extending/storage-providers.md#postgresql-with-pgvector) | DONE |
| 2 | [Azure Cosmos DB](extending/storage-providers.md#azure-cosmos-db) | DONE |
| 3 | [MongoDB](extending/storage-providers.md#mongodb) | DONE |
| 4 | [Redis 8](extending/storage-providers.md#redis-8) | DONE |
| 5 | [Qdrant](extending/storage-providers.md#qdrant) | DONE |
| 6 | [DynamoDB](extending/storage-providers.md#dynamodb) | DONE |
| 7 | [SQLite](extending/storage-providers.md#sqlite) | DONE |
| 8 | SQL Server and Azure SQL ([how to add it](extending/storage-providers.md#add-another-database-such-as-sql-server)) | PLANNED |

The stores from 2 to 7 are built on `SemdisStoreBase` ([ADR 0021](decisions/0021-store-base-and-scope-ledger.md)). They are tested against containers and emulators, not yet against managed services or clusters. SQL Server is not built yet: its container image runs on x64 only, so it could not be checked where the others were.

## Later

| Item | What it is | Status |
|---|---|---|
| Standalone server | A dockerized Semdis server other languages can call. See [servers and hosting](extending/servers-and-hosting.md). | PLANNED |
| Sources of answers | Save the documents an answer came from: ids, references or passages, set for each cache ([ADR 0025](decisions/0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md)). The chat middleware saves citations and gives them back ([ADR 0026](decisions/0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md)). See [the guide](guides/source-caching.md). | DONE |
| Engine steps 2 to 5 | Better match checks, scans that do not block writers, exact limits, and smaller contracts ([ADR 0007](decisions/0007-core-engine-frozen-until-redesign.md)). Step 1, the faster scan, is done, and so are the tenant half of step 4 and the first part of step 2: a store can return several candidates, and Serve mode can try them (`MaxCandidates`). The store provider seam stays experimental until step 5, the smaller contracts, has landed ([ADR 0028](decisions/0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md)). | PLANNED |
| HNSW index | `UseHnswIndex()`: approximate semantic lookups for very large in-memory scopes ([ADR 0031](decisions/0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md)). See [which index to choose](extending/indexes-and-algorithms.md#which-index-to-choose). | DONE |
| Eviction counter | A metric for evicted entries. It needs a change inside the engine. Today evictions are [not counted](components/telemetry/README.md#removals-and-evictions). | PLANNED |
| Lexical and sparse guards | Extra checks that can veto a match (for example, matching key words). They need step 2 of the engine. See [indexes and algorithms](extending/indexes-and-algorithms.md). | PLANNED |
| Durable agents guide and sample | How to use Semdis inside agent frameworks ([ADR 0008](decisions/0008-durable-agents-semdis-in-the-agent-chat-client.md)). | PLANNED |
| Background sweeper | `AddSweeper()` removes expired entries of every cache on a timer. See [hosting and DI](components/hosting-and-di/README.md#removing-expired-entries-on-a-timer) and [ADR 0022](decisions/0022-the-sweeper-lives-as-long-as-the-container.md). | DONE |
| Circuit breaker | `AddCircuitBreaker()` stops calling a failing store or embedder for a while. See [hosting and DI](components/hosting-and-di/README.md#circuit-breakers) and [ADR 0023](decisions/0023-circuit-breakers-count-cancelled-calls.md). | DONE |
| Embedding model evaluation guide | How to choose similarity thresholds with a real embedding model, with a way to measure them. See [choosing a threshold](guides/choosing-a-threshold.md) and `eval/Semdis.Eval`. | DONE |
| An outage is a miss | When the store or the embedder fails, `GetOrCreateAsync` calls the factory. `ThrowOnCacheFailure` makes it throw instead, which answers the earlier question on `FailureMode.Throw`. See [hosting and DI](components/hosting-and-di/README.md#when-the-cache-fails) and [ADR 0034](decisions/0034-a-cache-failure-is-a-miss-in-getorcreateasync.md). | DONE |
| Single-flight misses | `ShareConcurrentMisses` lets concurrent identical `GetOrCreateAsync` misses share one model call, within one process. The chat middleware is not covered. See [hosting and DI](components/hosting-and-di/README.md#sharing-concurrent-misses) and [ADR 0024](decisions/0024-shared-misses-belong-to-all-their-callers.md). | DONE |
| Per-tenant eviction fairness | `Limits:MaxTenantShare` makes a tenant over its share of the in-memory store evict its own entries. It is a cap, not a reservation. See [the share of a tenant](components/cache-engine/README.md#the-share-of-a-tenant) and [ADR 0030](decisions/0030-a-tenant-share-is-a-cap-not-a-reservation.md). | DONE |
| Erase a tenant | `RemoveTenantAsync` removes every cached answer of a tenant ([ADR 0032](decisions/0032-erasing-a-tenant-refuses-first-and-deletes-after.md)). Every store in this repository does it. See [erase a tenant](guides/privacy-and-isolation.md#erase-a-tenant). | DONE |
| Age limit for served answers | `MaxServedAge` refuses a hit that is too old and stores the fresh answer. See [the age of a served answer](components/chat-middleware/README.md#the-age-of-a-served-answer) and [ADR 0012](decisions/0012-serve-mode.md). | DONE |
| Tokens saved | Chat answers are saved with the tokens they cost, so a hit says what it saved. See [how many tokens a hit saved](components/chat-middleware/README.md#how-many-tokens-a-hit-saved). | DONE |

## Open decisions

| Question | Why it matters | Status |
|---|---|---|
| `UnsetTemperature` default | Today a request with no temperature is bypassed. See [ADR 0009](decisions/0009-unset-temperature-defaults-to-bypass.md). | DECISION NEEDED |
| Empty request context | Whether an empty `RequestContext` should be allowed or always be an error. | DECISION NEEDED |

## Related

- [Docs home](README.md)
- [Stability promise](../STABILITY.md)
- [Changelog](../CHANGELOG.md)
