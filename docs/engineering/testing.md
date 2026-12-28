# Testing

**What this is:** how the Semdis tests are organised, what each test project covers, the conventions to follow when you add a test, the special concurrency and allocation tests, and how to run everything. Read it before you write or run tests, or when a test fails for a reason that looks like timing or memory.

Semdis promises things that are easy to break quietly: no answer ever leaks between tenants, lookups allocate nothing, the cache never makes a request fail, the provider is called exactly once. Tests are how those promises are kept. Several of them are written as tests on purpose (see [ADR 0004](../decisions/0004-observe-mode-default-calls-provider-once.md) and [ADR 0006](../decisions/0006-normalized-exact-matching-no-added-latency.md)).

## Test projects

All of them use xUnit v3 on the Microsoft Testing Platform (package `xunit.v3.mtp-v2`), are `Exe` projects, and collect coverage through `Microsoft.Testing.Extensions.CodeCoverage`. The counts are the `[Fact]` and `[Theory]` methods found in each project on 23 December 2026; a theory runs several cases, so the real number of test cases is higher (`bash eng/lint.sh` with `SEMDIS_REQUIRE_DOCKER=true` on that day ran 2502 test cases: 2437 passed and 65 were skipped).

| Project | Methods | What it covers | Main helpers |
|---|---|---|---|
| `tests/Semdis.InMemory.Tests` | 333 | The engine in `Semdis.InMemory`: exact and normalized lookup, cosine lookup, scope isolation, expiry, limits, eviction, removal and tags, late-response protection, immutability, embedding validation, concurrency, allocation. | `TestData` (synthetic 8-dimension vectors for a return-policy FAQ), `GatedVectorIndexFactory` (a vector index that runs a callback while the store holds its read lock) |
| `tests/Semdis.Tests` | 200 | The `Semdis` package: the `SemdisCache` facade, dependency injection, options layering (defaults, per-cache, code), the composer, store selection and capability checks, embedder precedence, provider lookup, component invocation, and the cache metrics: every instrument and tag, store decorators, size gauges, and that metrics add no allocations and keep no dropped cache alive. Also the sweeper, the circuit breakers and shared misses. | `FakeEmbeddingGenerator` (deterministic bag-of-words embeddings with a call counter), `CoverageHelpers`, `CountingEvictionPolicy` |
| `tests/Semdis.Extensions.AI.Tests` | 336 | The `IChatClient` middleware: Observe and Bypass behaviour, bypass rules, fingerprinting, scope resolution, tenant isolation, privacy of logs and metrics, cancellation, failure isolation, streaming, telemetry, option validation, DI. No network. | `Support/Rig` (a fully wired middleware over a real in-memory cache with spies, a fake clock, logs, metrics and activity capture), `CountingChatClient`, `SpyCache`, `MutableOptionsMonitor` |
| `tests/Semdis.Testing.Tests` | 57 (plus the 84 kit tests, inherited six times) | The store conformance kit in `Semdis.Testing`: runs it against the real in-memory store, the same store with metrics on, the same store behind a circuit breaker, the same store behind the source guard, and the reference provider in `tests/Semdis.Testing.SampleProvider` (all pass) and against deliberately broken stores (each must fail the kit tests that cover its bug). It also tests `SemdisStoreBase` itself by pausing and failing single database calls, and with 2,000 random schedules. See [the store conformance kit](#the-store-conformance-kit). | `DelegatingStore`, `BrokenStoreFactory`, `ConformanceRunner` |
| `tests/Semdis.Storage.PostgreSql.Tests` | 51 (plus the 84 kit tests it inherits) | The PostgreSQL store against a real PostgreSQL with pgvector: the whole conformance kit, then what the kit cannot see (entries and versions survive a new data source, two caches do not share tables, cache names that look like derived names, identical questions in other scopes never hide a match, the optional HNSW index, a role with only row rights, processes creating the schema together, a missing index, batched compaction racing invalidations, a changed vector length fails clearly, missing tables, late writes racing invalidations and removals of their tenant on many connections, a removal of a tenant in batches racing other removals, a table without the columns for tenants, also while another session uses it, cancelling a command that waits on the database, cache and schema names that are not plain identifiers, long questions, wide vectors, how new tables store the vector and that existing tables are not altered, text PostgreSQL cannot hold, a lost connection, the facade with and without dependency injection). | `PostgresFixture` (one database for the run, a new schema per test) |
| `tests/Semdis.Dashboard.Tests` | 30 | The dashboard: who gets an answer (remote address, host name, environment, requests from other websites), response headers and the content security policy, that conventions such as `RequireAuthorization()` reach both endpoints, when the collector starts and stops, the feed for every kind of instrument, the limits on series and instruments, concurrent recording, and that no caller text reaches the feed. No browser: the page's script is not run. | `DashboardApp` (an app on ASP.NET Core's in-memory test server), `Feed` |
| `tests/Semdis.Architecture.Tests` | 29 | The repository's structure and layering rules (see [engineering overview](README.md#the-owners-rules)). `StructureRulesTests` uses reflection; `ArchitectureRulesTests` uses ArchUnitNET. | Allowlists inside the test files |
| `tests/Semdis.NoInMemory.Tests` | 6 | An application that [leaves out the in-memory engine](../components/hosting-and-di/README.md#leave-out-the-in-memory-engine): the output of this project has no `Semdis.InMemory.dll`. `AddSemdis`, `SemdisCache.Create` and the chat middleware must work on SQLite, and a cache that needs the engine must say what to do. | `FakeModel` |
| `tests/Semdis.Storage.CosmosDb.Tests` | 10 (plus the 84 kit tests) | The kit against the Cosmos DB vNext emulator, then the consistency and container checks, a client that weakens its reads, refused names, the 2 MB limit and many writes of one question. | `CosmosDbFixture` |
| `tests/Semdis.Storage.DynamoDb.Tests` | 8 (plus the 84 kit tests) | The kit against DynamoDB local, then the 400 KB limit, refused tables and writes that the SDK sends twice. | `DynamoDbFixture` |
| `tests/Semdis.Storage.Qdrant.Tests` | 20 (plus the 84 kit tests) | The kit against Qdrant, then the minimum server version, write consistency, replicas, strict mode, and large pages and answers. Also `QdrantSourceMapper`, up to a chat answer served with the documents of a search. | `QdrantFixture`, `RewritingInterceptor` |
| `tests/Semdis.Storage.Redis.Tests` | 12 (plus the 84 kit tests) | The kit against a durable Redis 8, then refused settings and replicas, restarts, a full server and the permissions the docs list. | `RedisFixture` |
| `tests/Semdis.Storage.MongoDb.Tests` | 8 (plus the 84 kit tests, run twice) | The kit against a standalone server and a single-node replica set, then linearizable state reads, the write race on one key, refused collections and names, a small sharded cluster, and the 16 MB limit. | `MongoDbFixture`, `MongoDbReplicaSetFixture` |
| `tests/Semdis.Storage.Sqlite.Tests` | 9 (plus the 84 kit tests) | The kit against a database file, then durability settings, table names, temporary tables, large removals, refused databases and connection strings, locks and the size limit. It needs no server. | `DatabaseFile` |

Layering of the test projects mirrors the packages: InMemory tests reference `Semdis.InMemory`, facade tests reference `Semdis` (and get `Semdis.InMemory` through it), middleware tests reference `Semdis.Extensions.AI`, the conformance-kit tests reference `Semdis.Testing`, `Semdis` and the reference provider, the PostgreSQL tests reference `Semdis.Storage.PostgreSql`, `Semdis.Testing` and `Semdis`, the tests of the six other stores reference their package and `Semdis.Testing` (those of Qdrant also `Semdis.Extensions.AI`), the dashboard tests reference `Semdis.Dashboard`, and the architecture tests load all thirteen packages.

Shared settings for every test project live in `tests/Directory.Build.props` (not packable, XML docs on, warning `CS1591` for missing docs off, `Microsoft.Extensions.Options` and `DependencyInjection.Abstractions` lifted to 11.x, or kept at the declared floor with `-p:SemdisFloorDependencies=true`). `tests/Shared` holds helpers that more than one test project compiles in. `ValidateOnStartAsync` runs the startup checks as a host does, whichever Options version is in use; call it instead of `IAsyncStartupValidator`, which Options 10 does not have.

## The store conformance kit

`src/Semdis.Testing` ships `SemdisStoreConformanceTests`, an abstract xUnit class that checks any `ISemdisStoreFactory` against the `ISemdisStore` contract (84 tests: lookups, thresholds, several candidates, cosine scoring of vectors that are not unit length, what a replaced entry keeps, scope isolation, version tokens, expiry with a fake clock, tags, limits, validation, cancellation, result and entry consistency, stats, non-ASCII exact matching, concurrent invalidation, large scopes, unusual text, separate caches, and for a store built on `SemdisStoreBase` the rules of its members). A database provider also overrides `SharesDataBetweenStores` to run the test with a second instance, and `FindsSeveralCandidates` when it implements `FindCandidatesAsync`. A provider derives from it and overrides `CreateFactory()`; see [storage providers](../extending/storage-providers.md#run-the-conformance-kit). Tests for capabilities the factory does not report are skipped.

How the kit is tested (`tests/Semdis.Testing.Tests`):

- `InMemoryStoreConformanceTests` runs the whole kit against `InMemoryStoreFactory`. Every test passes (two refusal tests are skipped because the in-memory store reports every capability).
- `MeteredStoreConformanceTests` runs it against the in-memory store wrapped in a `MeteredStore`: metrics must not change how a store behaves.
- `TwoStepIndexConformanceTests` runs it with the [two-step index](../extending/indexes-and-algorithms.md#the-two-step-index). An adapter spreads the kit's 8 dimensions over 192 and compresses from the first entry, because the index would otherwise fall back to the flat scan.
- `HnswIndexConformanceTests` runs it with the [HNSW index](../extending/indexes-and-algorithms.md#the-hnsw-index), with the graph from the first entry.
- `SampleStoreConformanceTests` runs the whole kit against the reference provider in `tests/Semdis.Testing.SampleProvider`, an asynchronous store built only on `Semdis.Abstractions`. Every test passes or is skipped for a capability it does not report.
- `BrokenStoreDetectionTests` proves the kit has teeth. `ConformanceRunner` runs every `[Fact]` of the kit by reflection against a factory, in the same process, and returns the names of the failing ones (xUnit has no way to run a derived suite and expect it to fail). Twenty-two deliberately broken stores are checked:
  - `ScopeIgnoringStore` puts every scope in one partition, including on a scoped remove.
  - `BrokenStoreFactory.IgnoringTheClock` builds a store the kit's fake clock never reaches, so nothing expires.
  - `TagIgnoringStore` drops tags and removes nothing by tag.
  - `VersionIgnoringStore` strips version tokens and reports a constant scope version.
  - `CancellationIgnoringStore` never passes the token on; a second case checks the token only after the work is done.
  - `StatusMislabellingStore` reports every write as `Replaced`.
  - `TombstoneCountingStore` keeps counting removed entries in its stats.
  - `CompatibilityFoldingStore` folds questions with NFKC instead of the shared NFC normalizer.
  - `LineJoiningStore` joins the lines of a question, so texts with a different layout match.
  - `QuestionLosingStore` returns the exact-match key instead of the question as stored.
  - `CheckThenWriteStore` checks the version token, then writes in a second step.
  - `UnnormalizedVectorStore` scores by the dot product of the raw vectors.
  - `StaleOptionsStore` keeps the first tags of a replaced entry; a second case keeps the first time to live.
  - `ExpiryAfterTopOneStore` takes the closest entry and checks its expiry afterwards.
  - `FirstPageStore` removes only the first page of the matches.
  - `CrowdedSearchStore` takes the closest entries of every scope before it filters by scope.
  - `TruncatingKeyStore` keys a question by its start only.
  - `ByteTextStore` keeps text as UTF-8 up to the first U+0000, and replaces an unpaired surrogate.
  - `OverflowingExpiryStore` lets a huge time to live overflow.
  - `DuplicatingStore` looks for a row and then inserts in a second step.
  - `DestroyingReplaceStore` removes the old entry when it rejects a write.
  - `SharedRemovalStore` tells two overlapping removals of one entry that both removed it.

  `FlawedStore` breaks one rule of a `SemdisStoreBase` provider at a time (an unguarded record write, a state write in two steps, a delete that ignores the entry id or other scopes, a short search, data shared by every cache).

  Each must fail exactly the kit tests that cover its bug: the test asserts the full list of failing kit tests, so an extra or a missing failure breaks it. Another case claims no tags and no time-to-live support but silently accepts them, and must fail the two refusal tests. A store that honestly refuses them (`RefusingStore`) passes. The control runs against the real in-memory store and the reference provider must report no failure.

## Conventions

1. **No network, no real clocks, no real models.** Embeddings are fixed synthetic vectors. Time is a `FakeTimeProvider` (the library bans `DateTime.Now`; see [banned APIs](quality-tools.md#banned-apis)). Provider clients are fakes. The exceptions are the `tests/Semdis.Storage.*.Tests` projects, which run against real databases (see [the database tests](#the-database-tests)).
2. **Names say what happens.** The style is `Method_Scenario_Expectation` (for example `OneChangedScopeField_ExactTextAndIdenticalVectorBothMiss`); some chat tests use a readable sentence with underscores (`Passthrough_preserves_updates_order_and_identity_no_buffering`). The `Async` suffix is not used on test methods; `VSTHRD200` is switched off under `tests/`.
3. **One concept per test class**, named after what it proves (`TenantIsolationTests`, `PrivacyTests`, `LateResponseTests`).
4. **Test classes are `public sealed`**, helpers are `internal sealed`.
5. **Assert the promise, not the implementation.** For example `rig.Inner.Calls == 1` proves the provider is called once without knowing how the handler is built.
6. **Fix the code or the test, never the analyzer.** The same rules apply to tests as to `src/` ([quality tools](quality-tools.md)), with the small relaxations listed in `.editorconfig` under `[tests/**/*.cs]`.
7. **Pin behaviour on purpose.** Some tests exist to freeze a decision. For example, init accessors on `CacheScope` report the property name as `ParamName`, and tests pin that.

## Tests that guard performance and safety

### Concurrency

`tests/Semdis.InMemory.Tests/ConcurrencyTests.cs` starts real dedicated threads released together by a `Barrier`, then hammers the store. Highlights:

- `C3_TenThousandConcurrentRequests_NoCrossBoundaryResults`: 10,000 operations on 16 threads across 600 scopes (50 tenants, 4 permission groups, 3 revisions). No result may cross a scope boundary.
- `Count_Is_Exact_When_Quiescent_And_Never_Negative_Under_Contention`.
- `Two_Step_Lookups_Find_Every_Stable_Entry_While_A_Writer_Changes_The_Scope`: readers of the two-step index beside a writer that keeps moving rows between its blocks. `Hnsw_Lookups_...` does the same with the HNSW index.

Tests use a 30 second timeout so a deadlock fails instead of hanging the run.

### Allocation

Lookups on the cache hot path must allocate nothing. These tests read `GC.GetAllocatedBytesForCurrentThread()` before and after a warmed-up call and assert the difference is zero.

| Test | Proves |
|---|---|
| `ComponentAllocationTests.Lookups_Allocate_Zero_Bytes_With_Guard_Observing_Policy_And_Gated_Index` (InMemory.Tests) | Exact and similar lookups allocate zero bytes even when every replaceable component is plugged in. |
| `TwoStepIndexMemoryTests.A_Lookup_Allocates_Nothing` (InMemory.Tests) | The two-step index allocates nothing, with the query buffer on the stack and from the pool. |
| `HnswIndexMemoryTests.A_Lookup_Allocates_Nothing` (InMemory.Tests) | The same for the HNSW index, also when so many entries have expired that it scans. A removal allocates nothing either. |
| `CoverageComponentInvocationTests.Injected_Components_Are_Invoked_And_Lookups_Stay_Allocation_Free` (Tests) | The same through the dependency-injection facade, and the injected components really ran. |
| `SemdisTests.An_Exact_Hit_Through_The_Facade_Allocates_Nothing` (Tests) | A facade exact hit allocates nothing. |
| `BypassZeroWorkTests` (Extensions.AI.Tests) | A bypassed chat request does zero cache, embedding and resolver work, and a bypass is allocation-checked. |

### The two-step index

Its promise is "the same answer as the flat scan", so `TwoStepIndexEquivalenceTests` makes the same random changes to both and compares slot and score exactly. `TwoStepIndexPartsTests` checks the two things that promise rests on: every version of the byte comparison equals a plain loop, and the computed maximum is never below the real score.

> **Careful:** the versions for processors other than yours are **skipped**, not passed. An ARM Mac never runs the x64 versions, and few x64 machines have AVX-VNNI and AVX-512 both.

### The HNSW index

`HnswIndexTests` makes the same random changes to an HNSW index and a flat one (`HnswIndexModel`). Every result must be live and have the exact score, and nearly all must be the best one. After each phase it checks the graph itself: links in both directions, no more links than allowed, every entry reachable, no trace of a removed one. The levels come from a fixed seed, so a failure repeats.

### Why the chat tests run one at a time

`tests/Semdis.Extensions.AI.Tests/AssemblyInfo.cs` sets `CollectionBehavior.CollectionPerAssembly`. The comment there explains: the Semdis `Meter` and `ActivitySource` are static, so a listener in one test would see, and slow, the hot path of another, and the allocation guard needs a quiet process. The suite is fast enough for this. `tests/Semdis.Dashboard.Tests` does the same, and the metrics tests in `tests/Semdis.Tests` run alone in one collection (`Metrics/MetricsGroup.cs`), because the `Semdis` meter of the cache is process-wide too.

> **Warning:** if you add a test that uses a static, process-wide listener or measures allocations, put it in a project that runs serially, or you will get flaky results that depend on test order.

### Isolation and privacy

`TenantIsolationTests` checks that the scope resolver runs per request, not once at registration. `PrivacyTests` plants "canary" strings (`CANARY-QUESTION-...`, `CANARY-TENANT-...`) in a request and asserts none appear in default logs, metrics or activity tags. Add a canary when you add a new log or tag.

## How to run

The repository pins the Microsoft Testing Platform runner in `global.json` (`"test": { "runner": "Microsoft.Testing.Platform" }`). With that, `dotnet test` takes the solution through `--solution`:

```sh
# everything, as CI does
dotnet test --solution Semdis.slnx -c Release

# with coverage (what eng/lint.sh does)
dotnet test --solution Semdis.slnx -c Release --no-build \
  --results-directory artifacts/test-results \
  --coverage --coverage-output-format cobertura

# one project
dotnet test --project tests/Semdis.InMemory.Tests -c Release

# one project, on the lowest dependency versions the packages declare; build again without the property afterwards
dotnet build Semdis.slnx -c Release -p:SemdisFloorDependencies=true
dotnet test --project tests/Semdis.Tests -c Release --no-build
```

- Each test project is also a plain executable, so `dotnet run --project tests/Semdis.Tests -c Release` runs that project directly.
- A test filter is passed through the runner. The exact flag names depend on the xUnit v3 / MTP version; run the test executable with `--help` to list them. This page does not guess them.
- The whole gate, including coverage and analyzers, is `eng/lint.sh` ([quality tools](quality-tools.md#the-local-gate)).
- CI runs the same tests on Ubuntu, Windows and macOS and uploads the results as an artifact. Its `floor` job runs the ones that need no container again on the lowest dependency versions.

## The database tests

The `tests/Semdis.Storage.*.Tests` projects run each store against a real database or an emulator. For all but SQLite, a fixture starts one container with Testcontainers for the whole run (the MongoDB tests start two, and a few Redis tests start their own), and every test works in a new schema, table, collection or key prefix, so each store starts empty. The clock is still a `FakeTimeProvider`: a store compares expiry with a time it sends, never with the database clock.

| Project | Image | Your own server instead |
|---|---|---|
| PostgreSQL | `pgvector/pgvector` | `SEMDIS_POSTGRES_CONNECTION` (needs pgvector and the right to create schemas) |
| Cosmos DB | the vNext emulator, pinned by digest | `SEMDIS_COSMOSDB_CONNECTION` |
| DynamoDB | `amazon/dynamodb-local`, pinned by digest | `SEMDIS_DYNAMODB_URL` |
| Qdrant | `qdrant/qdrant` | `SEMDIS_QDRANT_CONNECTION` |
| Redis | `redis:8-alpine` | `SEMDIS_REDIS_CONNECTION` |
| MongoDB | `mongo:8` | `SEMDIS_MONGODB_CONNECTION` and `SEMDIS_MONGODB_REPLICA_SET_CONNECTION` |
| SQLite | none | |

- **Without Docker** (or with Docker that cannot run Linux containers, as on GitHub's Windows and macOS runners) the tests that need a container are **skipped** with the reason, so `eng/lint.sh` stays green on any machine. The SQLite tests run everywhere.
- **On the Linux CI leg and in the release gate**, `SEMDIS_REQUIRE_DOCKER=true` turns a missing Docker into a failure, so a broken provider cannot hide behind a skip.
- **With a database of your own**, set the variable in the table; the fixture then starts no container and removes what the run created where it can.
- A full run needs a few gigabytes of free disk for the images and build output.

## What is not tested yet

The stores are not tested against managed cloud services, clusters, failover or power loss. SQL Server has no store, so no tests.

## Related

- [Engineering overview](README.md)
- [Quality tools](quality-tools.md): coverage, mutation testing, analyzers
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: chat middleware](../components/chat-middleware/README.md)
- [Decisions](../decisions/README.md)
