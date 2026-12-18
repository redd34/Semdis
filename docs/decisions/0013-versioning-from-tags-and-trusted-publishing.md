# ADR 0013: Versioning from tags and trusted publishing

**What this is:** the decision to take package versions from git tags and to publish to NuGet through trusted publishing instead of a stored API key. Read it to learn why the release process looks the way it does.

- **Status:** Accepted. Added with the release-readiness track (2026-12-17).

## Context

Before this, the version was typed in `src/Directory.Build.props` (`VersionPrefix` 0.1.0 and `VersionSuffix` `preview.1`). A release meant a commit to bump a number, and a local pack could not tell you which commit it came from. There was also no way to publish: no release workflow existed, and a long-lived NuGet API key stored in GitHub would be a secret that could leak.

## Decision

- **MinVer sets the version from tags** (`v` prefix). Tag `v0.1.0-preview.1` packs as `0.1.0-preview.1`; an untagged build is `0.1.0-preview.0.<N>`. MinVer runs at build time only (`PrivateAssets="all"`), so the packages gain no dependency. The hand-typed version properties were removed.
- **A `release` workflow runs on a `v*` tag.** It runs the full gate (`eng/lint.sh`), checks the packages with `eng/verify-packages.sh` and `dotnet-validate`, and only then publishes. Publishing is a separate job with its own narrow permissions.
- **NuGet trusted publishing, no stored key.** The publish job asks GitHub for an identity token (`id-token: write`), and the `NuGet/login` action swaps it for a short-lived key. The only setting is the nuget.org user name, held in a repository variable.

## Options considered

- **Hand-edited `VersionSuffix`:** simple, but easy to forget, and the version in git can differ from the tag.
- **Nerdbank.GitVersioning:** powerful, but needs a `version.json` and commits for each change; more than a small project needs.
- **Set the version only in the workflow:** local packs would then have a different version from released ones.
- **A stored NuGet API key:** works, but is a secret to rotate and protect.

## Consequences

- Every checkout that builds the `src/` projects needs git history and tags. CI, CodeQL and the deep-quality workflow check out with `fetch-depth: 0`. A shallow clone makes MinVer warn, and warnings are errors.
- The owner does a one-time setup on nuget.org and GitHub ([releasing](../engineering/releasing.md#one-time-setup-owner)).
- The release gate runs on Linux only. The three-system matrix already runs in `ci` on `main`, so repeating it at tag time would add cost for little.
- Not decided: signing packages, build provenance attestations, and a baseline for package validation (needs a first release).

## Related

- [Releasing](../engineering/releasing.md)
- [Quality tools](../engineering/quality-tools.md)
- [ADR 0010: lint and quality tooling](0010-lint-and-quality-tooling.md)
- [Decisions index](README.md)
