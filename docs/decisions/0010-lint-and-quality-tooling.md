# ADR 0010: Lint and quality tooling

**What this is:** the decision to run a broad set of analyzers in every build, one local script for the full gate, and heavier tools (inspections, mutation testing) on a schedule. Read it to learn why the build is strict and how to propose a change to the tooling.

- **Status:** Accepted. Added by commit `d4202c7` (2026-12-17, pull request #4). The owner asked for the .NET equivalent of linters and code-quality tools usable from the command line.

## Context

By then the repo already had the .NET analyzers, Meziantou, public API tracking and banned-API lists (`6c3f0ac`). The owner wanted more best-practice coverage, runnable locally and in CI, in a separate pull request from the restructure.

## Decision

- **In every build (warnings are errors):** .NET analyzers at `Recommended`, code style via `EnforceCodeStyleInBuild`, Meziantou.Analyzer, Roslynator (analyzers and formatting analyzers), SonarAnalyzer.CSharp, Microsoft.VisualStudio.Threading.Analyzers, BannedApiAnalyzers and PublicApiAnalyzers. Versions are in `Directory.Packages.props`.
- **Policy: every finding is fixed, or its rule is configured off with a reason**, repo-wide in `.globalconfig` or scoped to a file in `.editorconfig`. Core engine files get rule exceptions, not rewrites ([ADR 0007](0007-core-engine-frozen-until-redesign.md)).
- **One local gate:** `eng/lint.sh` and `eng/lint.ps1` mirror CI and add coverage, the Roslynator CLI, and optional `--deep` (JetBrains InspectCode) and `--mutation` (Stryker.NET) steps.
- **CI:** `ci` on every PR (three operating systems), `codeql` on PRs, `main` and weekly, `deep-quality` weekly or manual running `--deep --mutation`.
- **Tools are pinned** in `.config/dotnet-tools.json` and the SDK in `global.json`, so local and CI behave the same.
- **Architecture as tests:** the structure and layering rules became `tests/Semdis.Architecture.Tests` (ArchUnitNET plus reflection), moved out of the middleware tests.
- **Coverage on every CI run,** shown in the job summary. No threshold is enforced. Mutation thresholds are set (high 80, low 70, break 65) and run on the schedule only.

## Consequences

- A new analyzer version can add findings and break the build. Bump versions deliberately and fix or configure in the same pull request.
- The build is slower than a plain `dotnet build`. The slowest tools (InspectCode, Stryker) stay out of the pull request path on purpose.
- Rule exceptions accumulate in config files; each needs a comment. Review them when the engine is redesigned.
- Things not decided: a coverage floor, a recorded mutation-score baseline, and whether InspectCode or mutation should ever gate pull requests. See [quality tools](../engineering/quality-tools.md#coverage-and-mutation-testing).
- The workflows use different versions of the same GitHub actions (for example `actions/checkout@v4` in `ci.yml` and `@v7` in the others). This is how the files stand today; aligning them is a small follow-up, not a decision.

## Related

- [Quality tools](../engineering/quality-tools.md)
- [Engineering overview](../engineering/README.md)
- [Testing](../engineering/testing.md)
- [Decisions index](README.md)
