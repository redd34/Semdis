# Engineering

**What this is:** the rules of the Semdis repository and how they are enforced: namespaces, constants, interfaces, base classes, sealing, visibility, build settings, versioning and the pull request workflow. Read it before your first change, and again when a build fails with a rule you do not recognise. The pages in this section go deeper: [quality tools](quality-tools.md), [testing](testing.md), [releasing](releasing.md) and [benchmarks](benchmarks.md). The contributor-facing summary is [CONTRIBUTING.md](../../CONTRIBUTING.md).

The main idea: **a rule that only lives in a document gets broken.** Every rule below is checked by the compiler, an analyzer or a test, so a broken rule fails the build instead of waiting for a reviewer to notice.

## The owner's rules

These come from the repository owner's review of the first restructure (see [ADR 0001](../decisions/0001-namespaces-follow-folders.md), [0002](../decisions/0002-constants-in-one-file-per-package.md) and [0003](../decisions/0003-public-types-behind-interfaces-with-base-classes.md)). The restructure itself is commit `4762f2a`.

| # | Rule | Why | How it is enforced |
|---|---|---|---|
| 1 | **Namespaces follow folders.** `src/Semdis.Abstractions/Matching/` holds namespace `Semdis.Abstractions.Matching`. | You can find a type from its namespace and the reverse. A flat "everything in `Semdis`" namespace hides structure. | `dotnet_style_namespace_match_folder = true` in `.editorconfig`; `IDE0130` is an **error** in `.globalconfig`; test `E_Namespaces_Start_With_The_Assembly_Name`. |
| 2 | **One constants file per package.** Every constant, default value and fixed string lives in `Constants/<Package>Constants.cs`. | One place to look and to review defaults. No magic numbers scattered through logic. | Test `Constants_Namespaces_Hold_Only_Non_Public_Types`; mutation testing skips `Constants/*.cs` (see below). |
| 3 | **Public types sit behind interfaces.** Interfaces live in each package's `Interfaces/` folder. | Callers depend on contracts, and tests and providers can replace implementations. | Tests `A_*` and `B_*` in `StructureRulesTests`; ArchUnit rule `Interfaces_Reside_In_Interfaces_Namespaces`. |
| 4 | **Extension points get an abstract `<Concept>Base` class.** | A template class gives implementers the safe default behaviour and a stable place for later fixes. | Test `F_Base_Classes_Exist_Are_Abstract_And_Implement_Their_Interface`; ArchUnit rule `Base_Classes_Are_Abstract`. |
| 5 | **`sealed` only on value and result types.** | Sealed classes block substitution and testing. Data types and exceptions are the exception. | Test `C_Sealed_Classes_Are_Only_The_Allowed_Ones`. |
| 6 | **`internal` only on engine bookkeeping, constants classes and the `[LoggerMessage]` holder.** | Public behind an interface is the default; hiding is the exception and must be justified. | Test `D_Non_Public_Top_Level_Types_Are_Only_The_Allowed_Ones`. |
| 7 | **The engine in `Semdis.InMemory` changes in small, measured steps.** | The engine is thread-safe and allocation-free by careful design; changes need a plan, not a drive-by edit. | Convention plus a comment in `.editorconfig` (see [ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)). Not machine-checked. |

Sources: `.editorconfig`, `.globalconfig`, `tests/Semdis.Architecture.Tests/StructureRulesTests.cs`, `tests/Semdis.Architecture.Tests/ArchitectureRulesTests.cs`.

### How the structure tests work

`StructureRulesTests` loads the thirteen shipped assemblies by reflection and checks every top-level type. Each rule has a short **allowlist** written in the test file, and every allowlist entry carries a comment saying why. Several more tests (names ending `_Has_No_Redundant_Entries`, `_Has_No_Stale_Entries` or `_Is_Not_Stale`) fail when an allowlist entry is no longer needed, so the lists cannot silently grow stale.

| Allowlist in the test | What it holds today |
|---|---|
| Public classes without an interface or base class | Data types: `CacheEntry`, `CachedResponse`, `CacheScope`, the options classes (the database stores' included), `ChatRequestView`, `ChatProbe`, `CallDeadline`, `ChatRuntimeSettings`, `PreparedChatRequest`, `SemdisChatDependencies`, and the two startup-check marker types. |
| Sealed classes | `CacheEntry`, `CachedResponse`, `CacheScope`, the internal engine types `Partition` and `ExpiryTracker`, the internal `CircuitBreaker` and `SharedCalls` of the `Semdis` package, and the dashboard collector's internal types `InstrumentSeries`, `MetricSeries` and `SeriesBudget`. Exceptions and records are exempt by rule. |
| Non-public top-level types | `QuestionKey`, `Partition`, `ExpiryTracker`, the three dashboard collector types above, the `*Constants` classes, and the log holders `SemdisChatLog` and `DashboardLog`. |
| Namespaces outside the assembly name | The eight discoverability extensions (`AddSemdis`, `AddMetrics`, `AddSweeper`, `AddCircuitBreaker`, `AddSemdisChat`, `UseSemdis`, `AddSemdisDashboard`, `MapSemdisDashboard`). |
| Template base classes | `QuestionNormalizerBase`, `EvictionPolicyBase`, `SemdisStoreBase`, `SemdisStoreFactoryBase`, `ChatAdmissionPolicyBase`, `ChatEligibilityPolicyBase`, `ChatRequestFingerprinterBase`, `SemdisChatObserverBase`, `ChatHitVerifierBase`. |

One more check: a public static class may only hold extension methods, constants, properties and fields. Real work belongs in an injectable service. The two exceptions are the telemetry tag holder `ChatTags` and `EmbeddingValidator`, whose checks every store must apply identically (see [ADR 0014](../decisions/0014-async-store-contract.md)).

> **Note:** the eight extension files that keep a `Microsoft.*` namespace use `#pragma warning disable IDE0130` with a comment. This is the usual .NET convention: `services.AddSemdis()` should be discoverable without an extra `using`. The files are `SemdisServiceCollectionExtensions.cs`, `SemdisMetricsBuilderExtensions.cs`, `SemdisSweeperBuilderExtensions.cs` and `SemdisCircuitBreakerBuilderExtensions.cs` in `src/Semdis/DependencyInjection/`, `SemdisChatServiceCollectionExtensions.cs` and `SemdisChatClientBuilderExtensions.cs` in `src/Semdis.Extensions.AI/`, and `SemdisDashboardServiceCollectionExtensions.cs` and `SemdisDashboardEndpointRouteBuilderExtensions.cs` in `src/Semdis.Dashboard/Hosting/`.

### Constants: what the rule means exactly

Each package has one `internal static class` in `Constants/`: `AbstractionsConstants`, `InMemoryConstants`, `SemdisConstants`, `ChatConstants`, `PostgreSqlConstants`, `CosmosDbConstants`, `DynamoDbConstants`, `QdrantConstants`, `RedisConstants`, `MongoDbConstants`, `SqliteConstants`, `DashboardConstants`, `SemdisTestingConstants`. Inside, nested classes group the values (for example `Limits`, `Defaults`, `Messages`). Option default values live there too, so the default for a setting is never typed in two places.

Two details that surprise people:

- Some public types re-expose a constant, for example `CacheEntryOptions.MaxTags = AbstractionsConstants.Limits.MaxTags`. The value is still defined once in the constants file. The public alias exists because callers need to read it.
- `Semdis.Abstractions` shares its internals with `Semdis.InMemory` through `InternalsVisibleTo`. The other packages cannot see each other's constants, so each package owns its own file.

## Package layers

![Four runtime packages stacked, each depending only on those below](../assets/images/engineering/package-layers.svg)

*Figure 1. Dependencies point down. The picture shows four packages and one box for the store providers. `Semdis.Dashboard` (the local dashboard) references `Semdis` and ASP.NET Core. `Semdis.Testing` (the store conformance kit) and the seven `Semdis.Storage.*` packages reference only `Semdis.Abstractions` (each store also its database driver); no other package references any of them.*

The layering is checked in two ways: the project references in each `.csproj`, and the ArchUnitNET rules in `ArchitectureRulesTests` (among them `Abstractions_Depends_On_No_Other_Semdis_Assembly`, `InMemory_Depends_Only_On_Abstractions`, `Semdis_Does_Not_Depend_On_Extensions_AI`, `Semdis_Does_Not_Depend_On_Testing`, `Testing_Depends_Only_On_Abstractions`, `A_Storage_Package_Depends_Only_On_Abstractions`, `Semdis_Does_Not_Depend_On_A_Storage_Package`, `Nothing_Depends_On_The_Dashboard`, `Dashboard_Depends_Only_On_The_Core_Package`). Note that `Semdis` references both `Semdis.Abstractions` and `Semdis.InMemory`.

## Public API tracking

Every packable project tracks its public surface in `PublicAPI.Shipped.txt` and `PublicAPI.Unshipped.txt` (Microsoft.CodeAnalysis.PublicApiAnalyzers, added in `src/Directory.Build.props`). In `.globalconfig`, `RS0016`, `RS0017` and `RS0041` are errors, so adding, removing or changing a public member without updating the file fails the build. Until the first release `PublicAPI.Shipped.txt` holds only `#nullable enable`; everything lives in `PublicAPI.Unshipped.txt`.

The component interfaces that outside code may implement (`IVectorIndex`, `IQuestionNormalizer`, `IEvictionPolicy`, `IMatchGuard` and others) carry `[Experimental("SEMDIS001")]`; [STABILITY.md](../../STABILITY.md#experimental-apis) says for how long. The id is a constant in `AbstractionsConstants.Diagnostics.ExperimentalId`. `Directory.Build.props` suppresses `SEMDIS001` inside the repo; users opt in with `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>`.

## Build settings

All of these come from `Directory.Build.props` unless noted.

| Setting | Value | Why |
|---|---|---|
| Target framework | `net10.0`, `LangVersion` latest | Current .NET 10 and C# 14. |
| SDK | `global.json`: 10.0.103, `rollForward: latestPatch`, no prerelease | Local builds and CI run the same analyzers. A newer feature band once flagged an unused using that the older one did not (commit `fb838ba`). |
| Nullable, implicit usings | enabled | Standard. |
| `TreatWarningsAsErrors` | true (NuGet vulnerability warnings NU1901 to NU1904 stay warnings) | Warnings do not pile up. |
| `AnalysisLevel` / `AnalysisMode` | `10.0` / `Recommended` | The broad .NET analyzer set. |
| `EnforceCodeStyleInBuild` | true | `IDE*` rules run in the build, not only in the editor. |
| `Deterministic`, `ContinuousIntegrationBuild` | true (the second only when `CI=true`) | Reproducible packages. |
| Central package management | `Directory.Packages.props` | One version per package. Libraries floor at 10.0.x so .NET 10 hosts are not forced onto 11.x; tests and the sample use 11.x, and [a CI job](quality-tools.md#ci-workflows) runs the tests on the floors too. |
| Package validation | `EnablePackageValidation` | Catches breaking changes between releases once there is a baseline. |
| AOT | `IsAotCompatible` true by default; false in `Semdis`, `Semdis.Extensions.AI`, `Semdis.Dashboard` and `Semdis.Testing` | Options binding in `Semdis` and `Semdis.Extensions.AI` uses reflection, and the dashboard builds on `Semdis`. Abstractions and InMemory stay AOT-clean. |
| Banned APIs | `BannedSymbols.txt` (all packages) and `BannedSymbols.Engine.txt` (InMemory only) | See [quality tools](quality-tools.md#banned-apis). |

## Versioning and packages

The version comes from git tags (MinVer, configured in `src/Directory.Build.props`). Tag `v0.1.0-preview.1` makes every package `0.1.0-preview.1`; an untagged build is `0.1.0-preview.0.<N>`. All packages share one version. See [releasing](releasing.md) for the release steps and the one-time NuGet setup, [benchmarks](benchmarks.md) for speed numbers, and [STABILITY.md](../../STABILITY.md) for what may change before 1.0.

Licence: MIT. Package authorship metadata names Saurav Lall.

## Contributing workflow

1. **Branch from `main`.** Existing branches show the pattern: `structure-refactor`, `lint-tools`, `phase-2-chat-integration`. Short, lowercase, hyphenated, named for the change.
2. **Make the change, small and focused.** If you rename a public type, update `PublicAPI.Unshipped.txt` and the docs that mention it.
3. **Run the gate locally:** `eng/lint.sh` (macOS or Linux) or `eng/lint.ps1` (Windows). See [quality tools](quality-tools.md#the-local-gate).
4. **Open a pull request.** Pull requests are merged with a merge commit (`Merge pull request #N` commits in `git log`). A good description (suggested, not enforced) gives the why, the list of changes, and what you did not change.
5. **CI must pass.** The `ci` workflow builds, tests and analyses on Linux, Windows and macOS. CodeQL runs on pull requests too. See [CI workflows](quality-tools.md#ci-workflows).
6. **An engine change needs a reason, tests, and numbers from before and after** (rule 7). Raise it first.
7. **Fix a finding or configure the rule off with a reason.** Never leave a warning. The commit that added the tooling (`d4202c7`) set this policy: every finding is fixed, or its rule is configured off with a comment saying why.

## Related

- [Quality tools](quality-tools.md): every analyzer, how it is configured, how to run the gate
- [Testing](testing.md): test projects, conventions and how to run them
- [Releasing](releasing.md): versions from tags, the release workflow, one-time NuGet setup
- [Benchmarks](benchmarks.md): what is measured, how to rerun, results
- [CONTRIBUTING.md](../../CONTRIBUTING.md) and [STABILITY.md](../../STABILITY.md)
- [Decisions](../decisions/README.md): the reasoning behind each rule
- [Overview](../overview/README.md) and [Components](../components/README.md): what the code does
- [Docs writing guide](../CONTRIBUTING.md)
