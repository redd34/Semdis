# Testing

**What this is:** how the Semdis tests are organised, what each test project covers, the conventions to follow when you add a test, the special concurrency and allocation tests, and how to run everything. Read it before you write or run tests, or when a test fails for a reason that looks like timing or memory.

Semdis promises things that are easy to break quietly: no answer ever leaks between tenants, lookups allocate nothing, the cache never makes a request fail, the provider is called exactly once. Tests are how those promises are kept. Several of them are written as tests on purpose (see [ADR 0004](../decisions/0004-observe-mode-default-calls-provider-once.md) and [ADR 0006](../decisions/0006-normalized-exact-matching-no-added-latency.md)).

## Test projects

All five use xUnit v3 on the Microsoft Testing Platform (package `xunit.v3.mtp-v2`), are `Exe` projects, and collect coverage through `Microsoft.Testing.Extensions.CodeCoverage`. The counts are the `[Fact]` and `[Theory]` methods found in each project when this page was written; a theory runs several cases, so the real number of test cases is higher (the commit that added the chat middleware reports 708 test cases in total at that time).

| Project | Methods | What it covers | Main helpers |
|---|---|---|---|
| `tests/Semdis.InMemory.Tests` | 245 | The engine in `Semdis.InMemory`: exact and normalized lookup, cosine lookup, scope isolation, expiry, limits, eviction, removal and tags, late-response protection, immutability, embedding validation, concurrency, allocation. | `TestData` (synthetic 8-dimension vectors for a return-policy FAQ), `GatedVectorIndexFactory` (a vector index that runs a callback while the store holds its read lock) |
| `tests/Semdis.Tests` | 88 | The `Semdis` package: the `SemdisCache` facade, dependency injection, options layering (defaults, per-cache, code), the composer, store selection and capability checks, embedder precedence, provider lookup, component invocation. | `FakeEmbeddingGenerator` (deterministic bag-of-words embeddings with a call counter), `CoverageHelpers`, `CountingEvictionPolicy` |
| `tests/Semdis.Extensions.AI.Tests` | 136 | The `IChatClient` middleware: Observe and Bypass behaviour, bypass rules, fingerprinting, scope resolution, tenant isolation, privacy of logs and metrics, cancellation, failure isolation, streaming, telemetry, option validation, DI. No network. | `Support/Rig` (a fully wired middleware over a real in-memory cache with spies, a fake clock, logs, metrics and activity capture), `CountingChatClient`, `SpyCache`, `MutableOptionsMonitor` |
| `tests/Semdis.Testing.Tests` | 8 (plus the 53 kit tests it inherits) | The store conformance kit in `Semdis.Testing`: runs it against the real in-memory store (all pass) and against deliberately broken stores (each must fail the kit tests that cover its bug). See [the store conformance kit](#the-store-conformance-kit). | `DelegatingStore`, `BrokenStoreFactory`, `ConformanceRunner` |
| `tests/Semdis.Architecture.Tests` | 20 | The repository's structure and layering rules (see [engineering overview](README.md#the-owners-rules)). `StructureRulesTests` uses reflection; `ArchitectureRulesTests` uses ArchUnitNET. | Allowlists inside the test files |

Layering of the test projects mirrors the packages: InMemory tests reference `Semdis.InMemory`, facade tests reference `Semdis` (and get `Semdis.InMemory` through it), middleware tests reference `Semdis.Extensions.AI`, the conformance-kit tests reference `Semdis.Testing` and `Semdis`, and the architecture tests load all five packages.

Shared settings for every test project live in `tests/Directory.Build.props` (not packable, XML docs on, warning `CS1591` for missing docs off, `Microsoft.Extensions.Options` and `DependencyInjection.Abstractions` lifted to 11.x so tests can use `IAsyncStartupValidator`).

## The store conformance kit

`src/Semdis.Testing` ships `SemdisStoreConformanceTests`, an abstract xUnit class that checks any `ISemdisStoreFactory` against the `ISemdisStore` contract (53 tests: lookups, thresholds, scope isolation, version tokens, expiry with a fake clock, tags, limits, validation). A provider derives from it and overrides `CreateFactory()`; see [storage providers](../extending/storage-providers.md#run-the-conformance-kit). Tests for capabilities the factory does not report are skipped.

How the kit is tested (`tests/Semdis.Testing.Tests`):

- `InMemoryStoreConformanceTests` runs the whole kit against `InMemoryStoreFactory`. Every test passes (two refusal tests are skipped because the in-memory store reports every capability).
- `BrokenStoreDetectionTests` proves the kit has teeth. `ConformanceRunner` runs every `[Fact]` of the kit by reflection against a factory, in the same process, and returns the names of the failing ones (xUnit has no way to run a derived suite and expect it to fail). Four deliberately broken stores are checked: one that ignores scopes, including on a scoped remove (`ScopeIgnoringStore`), one that ignores expiry (the kit's fake clock never reaches it), one that ignores tags (`TagIgnoringStore`) and one that ignores version tokens (`VersionIgnoringStore`). Each must fail exactly the kit tests that cover its bug: the test asserts the full list of failing kit tests, so an extra or a missing failure breaks it. A fifth case claims no tags and no time-to-live support but silently accepts them, and must fail the two refusal tests. A store that honestly refuses them (`RefusingStore`) passes. The control run against the real in-memory store must report no failure.

## Conventions

1. **No network, no real clocks, no real models.** Embeddings are fixed synthetic vectors. Time is a `FakeTimeProvider` (the library bans `DateTime.Now`; see [banned APIs](quality-tools.md#banned-apis)). Provider clients are fakes.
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

Tests use a 30 second timeout so a deadlock fails instead of hanging the run.

### Allocation

Lookups on the cache hot path must allocate nothing. These tests read `GC.GetAllocatedBytesForCurrentThread()` before and after a warmed-up call and assert the difference is zero.

| Test | Proves |
|---|---|
| `ComponentAllocationTests.Lookups_Allocate_Zero_Bytes_With_Guard_Observing_Policy_And_Gated_Index` (InMemory.Tests) | Exact and similar lookups allocate zero bytes even when every replaceable component is plugged in. |
| `CoverageComponentInvocationTests.Injected_Components_Are_Invoked_And_Lookups_Stay_Allocation_Free` (Tests) | The same through the dependency-injection facade, and the injected components really ran. |
| `SemdisTests.An_Exact_Hit_Through_The_Facade_Allocates_Nothing` (Tests) | A facade exact hit allocates nothing. |
| `BypassZeroWorkTests` (Extensions.AI.Tests) | A bypassed chat request does zero cache, embedding and resolver work, and a bypass is allocation-checked. |

### Why the chat tests run one at a time

`tests/Semdis.Extensions.AI.Tests/AssemblyInfo.cs` sets `CollectionBehavior.CollectionPerAssembly`. The comment there explains: the Semdis `Meter` and `ActivitySource` are static, so a listener in one test would see, and slow, the hot path of another, and the allocation guard needs a quiet process. The suite is fast enough for this.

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

## What is not tested yet

> **PLANNED - not built yet:** storage providers for other databases (see [extending](../extending/README.md)). They have no code and so no tests. Nothing is decided about a shared test suite for providers. One option worth considering is a set of contract tests, run against every `ISemdisStore` implementation, so a new database is held to the same promises as the in-memory engine (scope isolation, expiry, limits, late-response protection). That kit does not exist yet.

## Related

- [Engineering overview](README.md)
- [Quality tools](quality-tools.md): coverage, mutation testing, analyzers
- [Components: cache engine](../components/cache-engine/README.md)
- [Components: chat middleware](../components/chat-middleware/README.md)
- [Decisions](../decisions/README.md)
