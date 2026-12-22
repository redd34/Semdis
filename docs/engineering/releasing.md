# Releasing

**What this is:** how a Semdis version is made, from the tag to NuGet, and what the owner must set up once on nuget.org and GitHub. Read it before you publish, or when a release run fails.

## How versions are chosen

The version is **not typed in any file**. It comes from git tags, using [MinVer](https://github.com/adamralph/minver) (a build-time tool: it adds no dependency to the packages). The settings are in `src/Directory.Build.props`.

| You have | The packages are |
|---|---|
| The commit tagged `v0.1.0-preview.1` | `0.1.0-preview.1` |
| Tag `v0.1.0` | `0.1.0` |
| A build with no tag at all | `0.1.0-preview.0.<N>`, where N is the number of commits so far |
| N commits after tag `v0.1.0-preview.1` | `0.1.0-preview.1.<N>` (a pre-release of what comes next) |
| N commits after tag `v0.1.0` | `0.1.1-preview.0.<N>` |

> **Note:** an untagged build is only for local use and CI. It is never published. The tag prefix is `v`, the minimum version is `0.1`, and the default pre-release phase is `preview`. Run `dotnet build` and read the package file names in `artifacts/packages` to see what you get.

Every package gets the same version. Because MinVer reads git history, a **shallow clone makes it warn**, and warnings are errors, so CI checks out with `fetch-depth: 0`.

## Make a release

1. Make sure `main` is green and has everything you want.
2. Update [CHANGELOG.md](../../CHANGELOG.md): move "Unreleased" entries under the new version heading and fix the compare links.
3. For 1.0 and later, move `PublicAPI.Unshipped.txt` entries into `PublicAPI.Shipped.txt`.
4. Tag a commit on `main` and push the tag:

   ```sh
   git tag v0.1.0-preview.1
   git push origin v0.1.0-preview.1
   ```

5. Watch the `release` workflow. It will:
   1. check that the tagged commit is on `main`;
   2. run the full gate, `eng/lint.sh` (restore, format, build with analyzers, tests, Roslynator, pack, package check);
   3. check that every package version equals the tag (`eng/verify-packages.sh --expect-version`);
   4. run `dotnet-validate` on each package (SourceLink and deterministic build);
   5. publish the `.nupkg` files to NuGet with trusted publishing (`dotnet nuget push` also pushes the matching `.snupkg` from the same folder, so there is no separate symbol push);
   6. create a GitHub release with generated notes and the packages attached (marked "pre-release" when the tag has a hyphen).

If the gate fails, nothing is published. Fix it on `main`, delete the tag (`git push --delete origin <tag>` and `git tag -d <tag>`), and tag again.

## What the package check looks at

`eng/verify-packages.sh` runs in `eng/lint.sh`, in CI and in the release. It checks every `.nupkg` in the folder, so a newly packable project is checked without changing the script. For each package it checks that there is a matching `.snupkg`, that the nuspec has the version, MIT license, README, repository URL and commit, that the package contains the library, its XML docs and the README, that the symbol package has the `.pdb`, and that all package versions are equal. For `Semdis.Dashboard` it also checks that the page's three files are embedded in the assembly and that the nuspec asks for the ASP.NET Core shared framework. It fails if the folder has no packages. SourceLink, deterministic builds, embedded untracked sources and `.snupkg` symbols are already switched on in `src/Directory.Build.props`; the .NET SDK includes the GitHub SourceLink support, so no extra package is needed.

> **Note:** package validation (`EnablePackageValidation`) has no earlier version set to compare against, so it only checks the package structure. A baseline is set per package, and only once that package has been published: `Semdis.Dashboard`, for example, first ships in `0.1.0-preview.4`.

## One-time setup (owner)

Publishing uses **NuGet trusted publishing**: GitHub proves who it is to nuget.org for each run, and nuget.org hands out a short-lived key. **No API key is stored anywhere.** Do this once:

1. **On nuget.org:** sign in, open your username menu, then **Trusted Publishing**, and add a policy with:
   - Repository owner: `redd34`
   - Repository: `Semdis`
   - Workflow file: `release.yml`
   - Environment: `nuget`
2. **On GitHub:** in the repository, **Settings > Environments**, create an environment named `nuget`. Optionally add yourself as a required reviewer, so every publish waits for your approval.
3. **On GitHub:** **Settings > Secrets and variables > Actions > Variables**, add a repository variable `NUGET_USER` with your nuget.org profile name (the username, not your email). It is a variable and not a secret because it is not sensitive.

> **Check the current nuget.org instructions** when you do this. Trusted publishing policies for a package id that is not published yet may need to be set at the account level, or may need the first upload to be done another way. The nuget.org page "Trusted Publishing" describes what is allowed today.

## If a publish fails

- The push uses `--skip-duplicate`, so re-running the failed job is safe: packages already on nuget.org are skipped.
- A version on nuget.org can never be reused or changed. If a package was published with a mistake, fix it and release the next version (for example `0.1.0-preview.2`). You can **unlist** a bad version on nuget.org.
- If the login step fails, check the policy fields above (they must match exactly, including the environment name), and that `NUGET_USER` is set.

## Related

- [Engineering overview](README.md)
- [Quality tools](quality-tools.md)
- [ADR 0013: versioning from tags and trusted publishing](../decisions/0013-versioning-from-tags-and-trusted-publishing.md)
- [STABILITY.md](../../STABILITY.md)
