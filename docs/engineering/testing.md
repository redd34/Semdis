# Testing

**What this is:** how the Semdis tests are organised, what each test project covers, the conventions to follow when you add a test, the special concurrency and allocation tests, and how to run everything. Read it before you write or run tests, or when a test fails for a reason that looks like timing or memory.

Semdis promises things that are easy to break quietly: no answer ever leaks between tenants, lookups allocate nothing, the cache never makes a request fail, the provider is called exactly once. Tests are how those promises are kept. Several of them are written as tests on purpose (see [ADR 0004](../decisions/0004-observe-mode-default-calls-provider-once.md) and [ADR 0006](../decisions/0006-normalized-exact-matching-no-added-latency.md)).

## Test projects

All of them use xUnit v3 on the Microsoft Testing Platform (package `xunit.v3.mtp-v2`), are `Exe` projects, and collect coverage through `Microsoft.Testing.Extensions.CodeCoverage`. The counts are the `[Fact]` and `[Theory]` methods found in each project on 21 December 2026; a theory runs several cases, so the real number of test cases is higher (`bash eng/lint.sh` on that day ran 1166 test cases: 1160 passed and 6 were skipped).

| Project | Methods | What it covers | Main helpers |
|---|---|---|---|
| `tests/Semdis.InMemory.Tests` | 281 | The engine in `Semdis.InMemory`: exact and normalized lookup, cosine lookup, scope isolation, expiry, limits, eviction, removal and tags, late-response protection, immutability, embedding validation, concurrency, allocation. | `TestData` (synthetic 8-dimension vectors for a return-policy FAQ), `GatedVectorIndexFactory` (a vector index that runs a callback while the store holds its read lock) |
| `tests/Semdis.Tests` | 130 (22 December) | The `Semdis` package: the `SemdisCache` facade, dependency injection, options layering (defaults, per-cache, code), the composer, store selection and capability checks, embedder precedence, provider lookup, component invocation, and the cache metrics: every instrument and tag, store decorators, size gauges, and that metrics add no allocations and keep no dropped cache alive. | `FakeEmbeddingGenerator` (deterministic bag-of-words embeddings with a call counter), `CoverageHelpers`, `CountingEvictionPolicy` |
| `tests/Semdis.Extensions.AI.Tests` | 240 | The `IChatClient` middleware: Observe and Bypass behaviour, bypass rules, fingerprinting, scope resolution, tenant isolation, privacy of logs and metrics, cancellation, failure isolation, streaming, telemetry, option validation, DI. No network. | `Support/Rig` (a fully wired middleware over a real in-memory cache with spies, a fake clock, logs, metrics and activity capture), `CountingChatClient`, `SpyCache`, `MutableOptionsMonitor` |
| `tests/Semdis.Testing.Tests` | 21 (plus the 57 kit tests, inherited five times) | The store conformance kit in `Semdis.Testing`: runs it against the real in-memory store, the same store with metrics on, the same store behind a circuit breaker, and the reference provider in `tests/Semdis.Testing.SampleProvider` (all pass) and against deliberately broken stores (each must fail the kit tests that cover its bug). See [the store conformance kit](#the-store-conformance-kit). | `DelegatingStore`, `BrokenStoreFactory`, `ConformanceRunner` |
| `tests/Semdis.Storage.PostgreSql.Tests` | 38 (23 December, plus the 57 kit tests it inherits) | The PostgreSQL store against a real PostgreSQL with pgvector: the whole conformance kit, then what the kit cannot see (entries and versions survive a new data source, two caches do not share tables, cache names that look like derived names, identical questions in other scopes never hide a match, the optional HNSW index, a role with only row rights, processes creating the schema together, a missing index, batched compaction racing invalidations, a changed vector length fails clearly, missing tables, late writes racing invalidations on many connections, cancelling a command that waits on the database, cache and schema names that are not plain identifiers, long questions, wide vectors, how new tables store the vector and that existing tables are not altered, text PostgreSQL cannot hold, a lost connection, the facade with and without dependency injection). | `PostgresFixture` (one database for the run, a new schema per test) |
| `tests/Semdis.Dashboard.Tests` | 29 (22 December) | The dashboard: who gets an answer (remote address, host name, environment, requests from other websites), response headers and the content security policy, that conventions such as `RequireAuthorization()` reach both endpoints, when the collector starts and stops, the feed for every kind of instrument, the limits on series and instruments, concurrent recording, and that no caller text reaches the feed. No browser: the page's script is not run. | `DashboardApp` (an app on ASP.NET Core's in-memory test server), `Feed` |
| `tests/Semdis.Architecture.Tests` | 28 (22 December) | The repository's structure and layering rules (see [engineering overview](README.md#the-owners-rules)). `StructureRulesTests` uses reflection; `ArchitectureRulesTests` uses ArchUnitNET. | Allowlists inside the test files |

Layering of the test projects mirrors the packages: InMemory tests reference `Semdis.InMemory`, facade tests reference `Semdis` (and get `Semdis.InMemory` through it), middleware tests reference `Semdis.Extensions.AI`, the conformance-kit tests reference `Semdis.Testing`, `Semdis` and the reference provider, the PostgreSQL tests reference `Semdis.Storage.PostgreSql`, `Semdis.Testing` and `Semdis`, the dashboard tests reference `Semdis.Dashboard`, and the architecture tests load all seven packages.

Shared settings for every test project live in `tests/Directory.Build.props` (not packable, XML docs on, warning `CS1591` for missing docs off, `Microsoft.Extensions.Options` and `DependencyInjection.Abstractions` lifted to 11.x so tests can use `IAsyncStartupValidator`).

## The store conformance kit

`src/Semdis.Testing` ships `SemdisStoreConformanceTests`, an abstract xUnit class that checks any `ISemdisStoreFactory` against the `ISemdisStore` contract (57 tests: lookups, thresholds, cosine scoring of vectors that are not unit length, what a replaced entry keeps, scope isolation, version tokens, expiry with a fake clock, tags, limits, validation, cancellation, result and entry consistency, stats, non-ASCII exact matching and concurrent invalidation). A provider derives from it and overrides `CreateFactory()`; see [storage providers](../extending/storage-providers.md#run-the-conformance-kit). Tests for capabilities the factory does not report are skipped.

How the kit is tested (`tests/Semdis.Testing.Tests`):

- `InMemoryStoreConformanceTests` runs the whole kit against `InMemoryStoreFactory`. Every test passes (two refusal tests are skipped because the in-memory store reports every capability).
- `MeteredStoreConformanceTests` runs it against the in-memory store wrapped in a `MeteredStore`: metrics must not change how a store behaves.
- `TwoStepIndexConformanceTests` runs it with the [two-step index](../extending/indexes-and-algorithms.md#the-two-step-index). An adapter spreads the kit's 8 dimensions over 192 and compresses from the first entry, because the index would otherwise fall back to the flat scan.
- `SampleStoreConformanceTests` runs the whole kit against the reference provider in `tests/Semdis.Testing.SampleProvider`, an asynchronous store built only on `Semdis.Abstractions`. Every test passes or is skipped for a capability it does not report.
- `BrokenStoreDetectionTests` proves the kit has teeth. `ConformanceRunner` runs every `[Fact]` of the kit by reflection against a factory, in the same process, and returns the names of the failing ones (xUnit has no way to run a derived suite and expect it to fail). Fourteen deliberately broken stores are checked:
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

  Each must fail exactly the kit tests that cover its bug: the test asserts the full list of failing kit tests, so an extra or a missing failure breaks it. Another case claims no tags and no time-to-live support but silently accepts them, and must fail the two refusal tests. A store that honestly refuses them (`RefusingStore`) passes. The control runs against the real in-memory store and the reference provider must report no failure.

## Conventions

1. **No network, no real clocks, no real models.** Embeddings are fixed synthetic vectors. Time is a `FakeTimeProvider` (the library bans `DateTime.Now`; see [banned APIs](quality-tools.md#banned-apis)). Provider clients are fakes. The one exception is `tests/Semdis.Storage.PostgreSql.Tests`, which needs a real database (see [the database tests](#the-database-tests)).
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
- `Two_Step_Lookups_Find_Every_Stable_Entry_While_A_Writer_Changes_The_Scope`: readers of the two-step index beside a writer that keeps moving rows between its blocks.

Tests use a 30 second timeout so a deadlock fails instead of hanging the run.

### Allocation

Lookups on the cache hot path must allocate nothing. These tests read `GC.GetAllocatedBytesForCurrentThread()` before and after a warmed-up call and assert the difference is zero.

| Test | Proves |
|---|---|
| `ComponentAllocationTests.Lookups_Allocate_Zero_Bytes_With_Guard_Observing_Policy_And_Gated_Index` (InMemory.Tests) | Exact and similar lookups allocate zero bytes even when every replaceable component is plugged in. |
| `TwoStepIndexMemoryTests.A_Lookup_Allocates_Nothing` (InMemory.Tests) | The two-step index allocates nothing, with the query buffer on the stack and from the pool. |
| `CoverageComponentInvocationTests.Injected_Components_Are_Invoked_And_Lookups_Stay_Allocation_Free` (Tests) | The same through the dependency-injection facade, and the injected components really ran. |
| `SemdisTests.An_Exact_Hit_Through_The_Facade_Allocates_Nothing` (Tests) | A facade exact hit allocates nothing. |
| `BypassZeroWorkTests` (Extensions.AI.Tests) | A bypassed chat request does zero cache, embedding and resolver work, and a bypass is allocation-checked. |

### The two-step index

Its promise is "the same answer as the flat scan", so `TwoStepIndexEquivalenceTests` makes the same random changes to both and compares slot and score exactly. `TwoStepIndexPartsTests` checks the two things that promise rests on: every version of the byte comparison equals a plain loop, and the computed maximum is never below the real score.

> **Careful:** the versions for processors other than yours are **skipped**, not passed. An ARM Mac never runs the x64 versions, and few x64 machines have AVX-VNNI and AVX-512 both.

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
```

- Each test project is also a plain executable, so `dotnet run --project tests/Semdis.Tests -c Release` runs that project directly.
- A test filter is passed through the runner. The exact flag names depend on the xUnit v3 / MTP version; run the test executable with `--help` to list them. This page does not guess them.
- The whole gate, including coverage and analyzers, is `eng/lint.sh` ([quality tools](quality-tools.md#the-local-gate)).
- CI runs the same tests on Ubuntu, Windows and macOS and uploads the results as an artifact.

## The database tests

`tests/Semdis.Storage.PostgreSql.Tests` needs PostgreSQL with pgvector. `PostgresFixture` starts one `pgvector/pgvector` container with Testcontainers for the whole run, and every test works in a new schema, so each store starts empty. Its clock is still a `FakeTimeProvider`: the store compares expiry with a time it sends, never with the database clock.

- **Without Docker** (or with Docker that cannot run Linux containers, as on GitHub's Windows and macOS runners) the tests that need the database are **skipped** with the reason, so `eng/lint.sh` stays green on any machine.
- **On the Linux CI leg and in the release gate**, `SEMDIS_REQUIRE_DOCKER=true` turns a missing Docker into a failure, so a broken provider cannot hide behind a skip.
- **With a database of your own**, set `SEMDIS_POSTGRES_CONNECTION` to its connection string (it needs pgvector and the right to create schemas); the fixture then starts no container, and drops every schema the run created when it ends.

## What is not tested yet

> **PLANNED - not built yet:** storage providers for more databases (see [extending](../extending/README.md)). They have no code and so no tests. Each will run the conformance kit, as the in-memory and PostgreSQL stores do.

## Related

- [Engineering overview](README.md)
- [Quality tools](quality-tools.md): coverage, mutation testing, analyzers
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: chat middleware](../components/chat-middleware/README.md)
- [Decisions](../decisions/README.md)
