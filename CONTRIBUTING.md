# Contributing to Semdis

Thanks for helping. Semdis is a small, strict codebase, so this page tells you the few things that will save you a review round.

## Build and test

You need the .NET 10 SDK (the exact version is in `global.json`).

```sh
dotnet build Semdis.slnx -c Release
dotnet test --solution Semdis.slnx -c Release
```

Before you open a pull request, run the full quality gate:

```sh
bash eng/lint.sh          # macOS and Linux
pwsh eng/lint.ps1         # Windows (needs bash from Git for Windows for the package check)
```

It restores, checks formatting, builds with every analyzer (warnings are errors), runs the tests with coverage, runs the Roslynator CLI, then packs the NuGet packages and checks them. If it passes locally, CI will pass. See [quality tools](docs/engineering/quality-tools.md) for what each step does.

## The rules in one table

These are checked by the build or by tests, so a broken rule fails fast. The reasons are in [docs/engineering](docs/engineering/README.md) and in the [decision records](docs/decisions/README.md).

| Rule | In short |
|---|---|
| Namespaces follow folders | `src/Semdis.InMemory/Matching/` holds `Semdis.InMemory.Matching`. |
| One constants file per package | Every constant, default and fixed string lives in the package's `Constants/<Name>Constants.cs`, one entry per line. |
| Public types sit behind interfaces | Interfaces live in the package's top-level `Interfaces/` folder. |
| Extension points get a `<Concept>Base` class | An abstract template class that implements the interface. |
| `sealed` only on value types, results, exceptions and records | So callers and tests can substitute behaviour. |
| `internal` only on engine bookkeeping, constants and log holders | Public behind an interface is the default. |
| Public API is tracked | Add new public members to `PublicAPI.Unshipped.txt` and give them XML docs. |
| The engine changes in small steps | A change to the logic under `src/Semdis.InMemory` needs a reason, tests, and numbers from before and after ([ADR 0007](docs/decisions/0007-core-engine-frozen-until-redesign.md)). Ask first. |

Fix every analyzer finding, or turn a rule off with a comment that says why. Never leave a warning.

## Pull request process

1. Branch from `main`. Use a short, lowercase, hyphenated name for the change.
2. Keep the change small and focused. Several small pull requests are easier to review than one large one.
3. Add or update tests. Never weaken, delete or skip a test to make a change pass.
4. Update the docs in `docs/` and add a line to [CHANGELOG.md](CHANGELOG.md) under "Unreleased".
5. Run `eng/lint.sh`.
6. Open the pull request and fill in the template. Describe why, what changed, and what you left alone.
7. CI must pass on Linux, Windows and macOS. Pull requests are merged with a merge commit.

## Adding a test

Tests live in `tests/`, one project per package. Read [testing](docs/engineering/testing.md) first. The short version: no network, no real clocks, fixed synthetic vectors, and test names that say what happens. The database stores' tests are the exception: they run against containers, and are skipped where Docker cannot run them.

## Reporting a bug

Open an issue with the bug form. Include the version, a minimal repro and what you expected. Never paste real tenant data, secrets or personal data. For a security problem, do not open an issue: follow [SECURITY.md](SECURITY.md).

## Releases and stability

Versions come from git tags; see [releasing](docs/engineering/releasing.md). What may change between 0.x versions is in [STABILITY.md](STABILITY.md).
