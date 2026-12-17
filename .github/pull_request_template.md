## What and why

<!-- What does this change, and why? What did you deliberately leave alone? -->

## Checklist

- [ ] `bash eng/lint.sh` passes (or `pwsh eng/lint.ps1` on Windows)
- [ ] Tests added or updated; no test weakened, deleted or skipped
- [ ] New public API is in `PublicAPI.Unshipped.txt` with XML docs
- [ ] Docs in `docs/` updated
- [ ] `CHANGELOG.md` has an entry under "Unreleased"
- [ ] No constants outside the package's `Constants/` file
- [ ] No logic changes in `src/Semdis.InMemory` (the engine is frozen), unless agreed first
- [ ] Behaviour of existing features is unchanged, or the change is described above
