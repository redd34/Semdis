# Quality tools

**What this is:** a list of every analyzer and tool that checks the Semdis code, what each one looks for, where it runs, how its rules are configured and why some rules are switched off. Read it when a build fails with an unfamiliar rule id, when you want to turn a rule off (you must say why), or when you want to run the full local gate. The tooling was added in commit `d4202c7` (pull request #4).

The principle, from that commit: **every finding is fixed, or its rule is configured off with a reason.** No warning is left to "fix later".

![The eight steps of eng/lint.sh in order](../assets/images/engineering/quality-gate.svg)

*Figure 1. The local gate. Steps 1 to 6 always run; the teal boxes are opt-in.*

## What runs where

| Tool | What it checks | In every build | `eng/lint.sh` | CI (`ci.yml`) | Weekly deep run |
|---|---|---|---|---|---|
| .NET analyzers (`AnalysisMode` Recommended) | Correctness, performance, API design (`CA*`) | yes | yes | yes | yes |
| Code style (`IDE*`, `EnforceCodeStyleInBuild`) | Namespaces, usings, braces, naming, formatting | yes | yes | yes | yes |
| Meziantou.Analyzer | Extra correctness and API-design rules (`MA*`) | yes | yes | yes | yes |
| Roslynator.Analyzers and Roslynator.Formatting.Analyzers | Code simplification and formatting (`RCS*`) | yes | yes | yes | yes |
| SonarAnalyzer.CSharp | Bugs, smells, security hotspots (`S*`) | yes | yes | yes | yes |
| Microsoft.VisualStudio.Threading.Analyzers | Async hygiene (`VSTHRD*`) | yes | yes | yes | yes |
| Microsoft.CodeAnalysis.BannedApiAnalyzers | Forbidden APIs from `BannedSymbols*.txt` (`RS0030`) | yes | yes | yes | yes |
| Microsoft.CodeAnalysis.PublicApiAnalyzers | Public API file stays in sync (`RS00xx`) | yes | yes | yes | yes |
| `dotnet format --verify-no-changes` | Whitespace and style are already applied | no | yes | yes | yes |
| Roslynator CLI (`dotnet roslynator analyze`) | The Roslynator rule set as a separate run | no | yes | Linux job only | yes |
| `eng/verify-packages.sh` | The packed packages carry the right metadata, docs and symbols | no | yes | Linux job only | yes |
| MinVer | Package version from git tags (build time only) | yes | yes | yes | yes |
| `dotnet-validate` | SourceLink and deterministic build of each package | no | no | no | no (release workflow only) |
| Code coverage + ReportGenerator | Which lines and branches tests reach | no | yes | yes, summary on Linux | yes |
| JetBrains InspectCode (`dotnet jb inspectcode`) | ReSharper inspections, a second opinion | no | only with `--deep` | no | yes |
| Stryker.NET | Mutation testing: do the tests notice changed code? | no | only with `--mutation` | no | yes |
| CodeQL | Security queries on the C# code | no | no | separate `codeql.yml` workflow | its own weekly run |

The analyzers marked "in every build" are package references: `Roslynator.*`, `SonarAnalyzer.CSharp`, `Microsoft.VisualStudio.Threading.Analyzers`, `Meziantou.Analyzer` and `BannedApiAnalyzers` are `GlobalPackageReference` items in `Directory.Packages.props`, so they apply to **every** project, tests and sample included. `PublicApiAnalyzers` is added only to the `src/` projects by `src/Directory.Build.props`. Because warnings are errors, a violation fails the build.

## The local gate

`eng/lint.sh` (macOS, Linux) and `eng/lint.ps1` (Windows PowerShell) run the same steps in the same order. They stop at the first failure.

```sh
eng/lint.sh                 # steps 1 to 7
eng/lint.sh --deep          # adds ReSharper InspectCode
eng/lint.sh --mutation      # adds Stryker mutation testing
eng/lint.sh --deep --mutation
eng/lint.sh --deep-only     # just InspectCode (restore, build, inspect); what CI runs
eng/lint.sh --mutation-only # just Stryker over every source project
eng/lint.sh --mutation-only --project Semdis.InMemory   # one project; what each CI matrix leg runs (STRYKER_PROJECT also works)
```

```powershell
eng/lint.ps1 -Deep -Mutation
eng/lint.ps1 -DeepOnly     # or -MutationOnly [-Project Semdis.InMemory]
```

| Step | Command (from `eng/lint.sh`) | Notes |
|---|---|---|
| 1. Restore | `dotnet tool restore`, `dotnet restore Semdis.slnx` | Tools come from `.config/dotnet-tools.json`. |
| 2. Format | `dotnet format Semdis.slnx --verify-no-changes --no-restore` | Verify only. It reports, it does not rewrite. Run `dotnet format Semdis.slnx` yourself to fix. |
| 3. Build | `dotnet build Semdis.slnx -c Release --no-restore` | All in-build analyzers run here; warnings are errors. |
| 4. Test | `dotnet test --solution Semdis.slnx -c Release --no-build --coverage --coverage-output-format cobertura` | Results go to `artifacts/test-results`. |
| 5. Coverage report | `dotnet reportgenerator ...` | Filters to `+Semdis*;-*.Tests`; prints `artifacts/coverage/Summary.txt`. |
| 6. Roslynator | `dotnet roslynator analyze Semdis.slnx --severity-level warning --ignore-compiler-diagnostics --ignored-diagnostics RS0025` | `RS0025` is excluded because the CLI loads the PublicAPI files twice and calls every symbol a duplicate. The real build does not. |
| 7. Pack and verify | `dotnet pack Semdis.slnx -c Release --no-build --output artifacts/packages`, then `bash eng/verify-packages.sh` | Packs every packable project and checks each package offline: version, license, README, repository commit, XML docs, symbols. See [releasing](releasing.md). |
| 8. InspectCode (`--deep`) | `dotnet jb inspectcode ... --severity=WARNING` | The tool exits 0 even with findings, so the script greps the SARIF file for `"ruleId"` and fails if any are present. |
| 9. Stryker (`--mutation`) | `dotnet dotnet-stryker --config-file stryker-config.json --output artifacts/stryker` | Uses the Microsoft Testing Platform runner. |

The `artifacts/` folder is git-ignored. Open `artifacts/coverage/index.html` for the coverage report.

### Pinned tools

| Tool | Version | Command |
|---|---|---|
| `roslynator.dotnet.cli` | 1.0.2 | `dotnet roslynator` |
| `dotnet-stryker` | 5.2.0 | `dotnet dotnet-stryker` |
| `jetbrains.resharper.globaltools` | 2026.3.1 | `dotnet jb` |
| `dotnet-reportgenerator-globaltool` | 5.6.3 | `dotnet reportgenerator` |
| `dotnet-validate` | 0.0.1-preview.582 | `dotnet dotnet-validate` (used by the release workflow) |

Source: `.config/dotnet-tools.json`. All have `rollForward: false`, so a new version is an explicit change.

## CI workflows

| Workflow | Triggers | What it does | Source |
|---|---|---|---|
| `ci` | push to `main`, every pull request | On Ubuntu, Windows and macOS: restore tools, restore, format check, Release build, test with coverage. On Ubuntu only: coverage summary in the job summary and Roslynator, and `SEMDIS_REQUIRE_DOCKER=true`, so the database store tests must run in Docker there (those that need a container are skipped on Windows and macOS, whose runners cannot run Linux containers). Uploads test results. 30 minute limit. A second job, `floor`, builds on Ubuntu with the lowest dependency versions the packages declare and runs the tests that need no container. 20 minute limit. | `.github/workflows/ci.yml` |
| `release` | push of a `v*` tag | Checks the tag is on `main`, runs `eng/lint.sh`, checks packages against the tag, runs `dotnet-validate`, publishes to NuGet with trusted publishing (no stored key), creates a GitHub release. See [releasing](releasing.md). | `.github/workflows/release.yml` |
| `codeql` | push to `main`, pull requests, weekly (Monday 03:17 UTC) | Manual build with `TreatWarningsAsErrors=false` (CodeQL only needs the compiled output), then CodeQL analysis for C#. | `.github/workflows/codeql.yml` |
| `deep-quality` | manual (`workflow_dispatch`), weekly (Sunday 04:43 UTC) | Two independent Ubuntu jobs, so one cannot mask the other: `inspectcode` (`eng/lint.sh --deep-only`, 45 minute limit, uploads `inspectcode-artifacts`) and `mutation` (a matrix with one leg per source project, `fail-fast: false`, `eng/lint.sh --mutation-only` with `STRYKER_PROJECT`, `SEMDIS_REQUIRE_DOCKER=true`, 300 minute limit per leg, uploads `stryker-<project>`). | `.github/workflows/deep-quality.yml` |

Every action in the workflows is pinned by full commit SHA with a `# vX.Y.Z` comment, and `.github/dependabot.yml` proposes weekly, grouped updates for NuGet packages and actions. Dependabot is told not to raise the 10.0.x dependency floors (`Microsoft.Extensions.*`, `System.Numerics.Tensors`, and Npgsql, whose next major needs `Microsoft.Extensions.*` 11) to a new major, because `Directory.Packages.props` keeps them there on purpose.

**Dependency floors.** The packages accept `Microsoft.Extensions.*` from 10.x, and the tests normally run on 11.x. `-p:SemdisFloorDependencies=true` makes every project use the lowest versions the packages declare, and the `floor` job of `ci` builds and tests that way, so both ends of the range are checked. To run it yourself, see [testing](testing.md#how-to-run).

Mutation testing and InspectCode are slow, so they are not part of the pull request gate. Run them locally or wait for the weekly run.

## How rules are configured

Two files hold the policy.

- **`.editorconfig`** holds style preferences, naming rules (`s_camelCase` for private static fields, `_camelCase` for private fields, PascalCase for private constants), and the **path-scoped** overrides (a section such as `[src/Semdis.InMemory/InMemoryStore.cs]`).
- **`.globalconfig`** holds repo-wide severities, for example `dotnet_diagnostic.IDE0130.severity = error`.

Rules of the house:

1. **Severity changes need a comment** saying why. Most entries in the files already have one.
2. **Prefer a scoped override** (one file) over a repo-wide one.
3. **Avoid inline suppressions.** Today there are eight `#pragma warning disable IDE0130` lines (the `AddSemdis`, `AddMetrics`, `AddSweeper`, `AddCircuitBreaker`, `AddSemdisChat`, `UseSemdis`, `AddSemdisDashboard` and `MapSemdisDashboard` namespaces), a few attributes for trimming and AOT warnings on reflection-based option binding, the undisposed-field suppressions on `Partition` and `SharedCalls`, and a handful in tests. Each has a justification or a comment next to it.

### Rules that are errors

| Rule | Meaning |
|---|---|
| `IDE0130` | Namespace must match the folder. See [ADR 0001](../decisions/0001-namespaces-follow-folders.md). |
| `CA1852` | A non-public type that nothing derives from must be sealed (this is why the internal engine types `Partition` and `ExpiryTracker` are sealed). It does not apply to public classes, so the "sealed only on value and result types" rule does not conflict with it. |
| `RS0016`, `RS0017`, `RS0041` | Public API files out of sync: a public symbol is missing from the file (`RS0016`), the file lists a symbol that no longer exists (`RS0017`), or a public signature uses an oblivious (non-annotated) nullable type (`RS0041`). |

`csharp_style_namespace_declarations = file_scoped:error` (file-scoped namespaces) is also an error.

### Rules that are switched off, and why

These are summarised from the comments in `.globalconfig` and `.editorconfig`.

| Rule | Where | Reason |
|---|---|---|
| `CA1062`, `MA0004`, `MA0001`, `MA0016`, `CA1303`, `CA1716` | repo-wide, off | The config files give no reason for these six. In order: `CA1062` validate arguments of public methods; `MA0004` use `ConfigureAwait` on awaited tasks; `MA0001` pass a `StringComparison`; `MA0016` prefer collection abstractions over concrete types in signatures; `CA1303` do not pass literals as localized parameters; `CA1716` identifiers should not match reserved keywords. (`MA0004` is the Meziantou rule; the `ConfigureAwait(false)` requirement is enforced by `CA2007`, which stays on.) Unknown: the owner's exact reasons. Add a comment in `.globalconfig` when you next touch them. |
| `VSTHRD001`, `002`, `004`, `010`, `011`, `012`, `109` | repo-wide, off | They guard `JoinableTaskFactory` and Visual Studio main-thread deadlocks. Semdis uses neither. The generic async rules (`VSTHRD100` to `108`, `110`, `200`) stay on. |
| `VSTHRD003` | repo-wide, off | Awaiting a `Task` handed in as a parameter or field is normal without `JoinableTaskFactory`; the rule only guards deadlocks of that kind. |
| `VSTHRD111` | repo-wide, off | It demands `ConfigureAwait(true)`, which contradicts `CA2007` (`ConfigureAwait(false)`) that the repo enforces. |
| `CA1873` | suggestion | Log arguments are enum-to-string lookups and the guard analyzer cannot see through the source-generated log methods. |
| `MA0015`, `CA2208`, `S3236` | `InMemoryStoreOptions.cs`, `CacheScope.cs` | Init accessors report the property name as `ParamName` on purpose; tests pin that behaviour. |
| `S2328` and a ReSharper twin | `CacheScope.cs` | `GetHashCode` only reads a lazily computed cache of immutable state. |
| `S3267` | `Sha256ChatRequestFingerprinter.cs`, `BuiltInChatBypassRules.cs`, `InMemoryStore.cs` | Plain loops on purpose, to avoid closure and iterator allocations on the hot path. |
| `S1121` and ReSharper inspections | `InMemoryStore.cs`, `QuestionKey.cs` (now in `Semdis.Abstractions`) | Core engine file: engine logic does not change to satisfy a rule ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)). |
| `S2094` | the two `*StartupCheck.cs` files | Marker options types resolved by `ValidateOnStart`; intentionally empty. |
| `VSTHRD200`, `CA2007` | `src/Semdis.Testing/Conformance/*.cs` | The conformance kit is xUnit test code shipped as a package: test names take no `Async` suffix, and xUnit forbids `ConfigureAwait(false)` in test methods (`xUnit1030`). |
| `VSTHRD200`, some ReSharper rules | `tests/**` | Test names follow `Method_Scenario_Expectation`, so the `Async` suffix does not apply. Concurrency tests capture disposables in tasks awaited before scope exit. |
| `S1215` | `FailureIsolationTests.cs`, `SizeGaugeTests.cs` | These tests force `GC.Collect`, to prove unobserved-exception isolation and that metrics keep no dropped cache alive. |
| Several ReSharper rules | repo-wide | `inconsistent_naming` and `check_namespace` duplicate `IDE1006`/`IDE0130`, which stay the single source of truth. Unused public properties exist for consumers. Defensive null handling for callers without nullable annotations stays. |

`Semdis.slnx.DotSettings` switches off a few Sonar and Threading rules **inside InspectCode only** (`S1121`, `S1215`, `S2094`, `S3236`, `S3267`, `VSTHRD200`). Reason, from the file: InspectCode re-reports Roslyn diagnostics but ignores their `.editorconfig` severities, including path-scoped sections, while the Release build already enforces them with the scoped policy.

### Banned APIs

`BannedSymbols.txt` applies to every packable project. It bans, with a message pointing to the replacement:

- `DateTime.Now/UtcNow`, `DateTimeOffset.Now/UtcNow`, `Environment.TickCount` (use `TimeProvider`)
- `Thread.Sleep`, `Task.Wait`, `Task.WaitAll`, `Task.WaitAny`, `Task<T>.Result` and `GetResult()` on awaiters (never block)
- `GC.Collect`, `System.Console` (libraries should not do either)
- `new Random()` (use `Random.Shared`)
- `Environment.GetEnvironmentVariable` (settings come through Options)

`BannedSymbols.Engine.txt` applies **only** to `Semdis.InMemory` and adds: no LINQ (`Enumerable`, `Queryable`) on the hot path, no `ReaderWriterLock` (use `ReaderWriterLockSlim`), and no `Task.Run` ("engine must not hop threads").

## Coverage and mutation testing

**Coverage** is collected with `Microsoft.Testing.Extensions.CodeCoverage` and summarised by ReportGenerator. There is **no enforced coverage threshold**. For orientation: the local run recorded on 21 December 2026 (`artifacts/coverage/Summary.txt`, six assemblies, 128 classes) showed **94.7% line coverage** and **89.2% branch coverage**. That is a snapshot, not a contract; run the gate to get today's numbers.

**Mutation testing** (Stryker.NET 5.2.0) rewrites the code in small ways ("mutants", such as flipping `<` to `<=`) and checks that a test fails. A mutant that survives means a gap in the tests. Configuration is `stryker-config.json`:

| Setting | Value | Meaning |
|---|---|---|
| `test-runner` | `mtp` | Microsoft Testing Platform. The commit message calls this runner preview. |
| `mutate` | `!**/Constants/*.cs` | Constants files are skipped. Changing a value there is not interesting logic. |
| `ignore-methods` | `ConfigureAwait` | The `false` passed to `ConfigureAwait` is not mutated: no test can tell `ConfigureAwait(true)` from `ConfigureAwait(false)`, so those mutants only lowered the score. |
| thresholds | `high` 90, `low` 83, `break` 65 | Score 90 or more is green, below 83 is a warning, **below 65 fails the run**. Stryker requires `low` to be at least `break`, so `low` is the highest per-project `break` below. CI overrides `break` per project with `--break-at` (from `STRYKER_BREAK`, set in the workflow matrix); the 65 applies to local whole-solution runs. |
| reporters | html, progress, json | Reports land in `artifacts/stryker/reports/`. |
| `coverage-analysis` | `perTest` (default) | Each mutant runs only the tests that cover it. |

CI runs one matrix leg per project (`Semdis.Abstractions`, `Semdis.InMemory`, `Semdis`, `Semdis.Extensions.AI`, `Semdis.Dashboard`, `Semdis.Storage.PostgreSql`) with `--project <name>.csproj`, which Stryker 5.2.0 accepts in solution mode. The first whole-solution run created 4305 mutants and hit the 120 minute limit with no score, because every project's mutants were tested one after another. `Semdis.Testing` is a test kit that the tests use as a tool; its behaviour is checked by `Semdis.Testing.Tests`, but a score for it would mostly measure test helpers, so it is not mutated. Each leg runs all test projects that reference its project, because the solution mode cannot narrow `test-projects`. The `Semdis.Abstractions` leg is the exception: the tests of the Cosmos DB, DynamoDB, MongoDB, Qdrant and Redis stores reference it too and start containers, so `eng/lint.sh` gives Stryker a copy of the solution without them (`Semdis.mutation.slnx`, removed afterwards). The six newer stores have no leg of their own yet.

> **Note:** no mutation-score baseline is recorded in the repository. The only local report on file covers a small partial run and is not a meaningful baseline. The first full `--mutation` run should be written down here once it exists.

## Adding or changing a rule

1. Reproduce the finding with `eng/lint.sh`.
2. Fix the code if you can. Do not touch `src/Semdis.InMemory` logic to satisfy a style rule ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)); configure it off for that file with a reason instead, as the existing `InMemoryStore.cs` entries do.
3. If the rule is wrong for this repo, edit `.globalconfig` (repo-wide) or a path-scoped section in `.editorconfig`, with a comment.
4. If the rule only fires in InspectCode, use `Semdis.slnx.DotSettings` or a `resharper_*` key.
5. Mention the change in the pull request. See [ADR 0010](../decisions/0010-lint-and-quality-tooling.md).

## Related

- [Engineering overview](README.md): the owner's rules and how they are enforced
- [Testing](testing.md): how tests are organised and run
- [ADR 0010: lint and quality tooling](../decisions/0010-lint-and-quality-tooling.md)
- [Decisions](../decisions/README.md)

**Measured scores** (run [50769923638](https://github.com/redd34/Semdis/actions/runs/50769923638), 21 December 2026, `ubuntu-latest`, one matrix leg per project; score = (killed + timeout) / (killed + timeout + survived + no coverage)):

| Project | Killed | Timeout | Survived | No coverage | Score | Leg time | `break` |
|---|---|---|---|---|---|---|---|
| Semdis.Abstractions | 199 | 3 | 24 | 5 | 87.45% | 33 min | 82 |
| Semdis.InMemory | 377 | 11 | 76 | 13 | 81.34% | 33 min | 76 |
| Semdis | 191 | 0 | 75 | 17 | 67.49% | 10 min | 63 |
| Semdis.Extensions.AI | 1090 | 7 | 346 | 109 | 70.68% | 67 min (74 min on the confirming run) | 66 |
| Semdis.Storage.PostgreSql | 94 | 2 | 62 | 4 | 59.26% | 8 min | 55 (now 83, see below) |

`Semdis.Dashboard` is newer than this run and has no measured score. Its `break` is the default 65 until the first run that includes it. Stryker mutates only its C#, not the page's script.

Run [50790459706](https://github.com/redd34/Semdis/actions/runs/50790459706) with these thresholds passed in every leg (26, 33, 9, 74 and 8 minutes). Each `break` sits about 4 to 5 points under the measured score. Three projects are below the old global 65 or close to it; the thresholds record that rather than hide it. Weakest files (survived plus no-coverage mutants): `Sha256ChatRequestFingerprinter.cs` (77), `InMemoryStore.cs` (63), `PgVectorStore.cs` (66), `ObserveSession.cs` (51), `ChatProbeRunner.cs` (48), `SemdisChatBuilder.cs` (42), `SemdisCacheOptionsValidator.cs` (20), `SemdisScopedCache.cs` (20). Raise each `break` as these are fixed.

**22 December 2026, `Semdis.Storage.PostgreSql`:** new tests (`PgVectorStoreTests.Guards.cs`) and the `ConfigureAwait` exclusion took a local run (macOS, PostgreSQL 18 with pgvector) to **87.60%**: 102 killed, 2 timeout, 12 survived, 3 no coverage. Its `break` is now 83. What is left in `PgVectorStore.cs` needs a pgvector older than 0.8 or a lost schema-creation race to reach, or cannot be seen from outside (a cancellation check just before a driver call that makes the same check). The exclusion also removes undetectable mutants from the other projects, so their scores can only rise against the table above; their `break` values are unchanged until the next CI run measures them.
