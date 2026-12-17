# ADR 0002: Constants live in one file per package

**What this is:** the decision to keep every constant, default value and fixed string in a single `Constants/` file per package. Read it before you add a magic number or a default.

- **Status:** Accepted. Recorded in git by commit `4762f2a` (2026-12-17).

## Context

Constants and option defaults were scattered through the logic files, for example timeouts and temperature limits sitting next to the code that used them. The owner's review: "I really hate it when we have constants in the file", and asked for all constants in one file. The project is split into four packages, and one package can only see another's internals if the type is public or shared through `InternalsVisibleTo`, so one global file was not possible.

## Decision

- Each package has exactly one constants file, holding **every** const, default value and fixed string:
  - `src/Semdis.Abstractions/Constants/AbstractionsConstants.cs`
  - `src/Semdis.InMemory/Constants/InMemoryConstants.cs`
  - `src/Semdis/Constants/SemdisConstants.cs`
  - `src/Semdis.Extensions.AI/Constants/ChatConstants.cs`
- Each is an `internal static class` with nested classes that group values (`Limits`, `Defaults`, `Messages`, and so on).
- Where a **public** type must expose a value to callers, it declares a `public const` that points at the constants file, so the value is still defined once. Example: `CacheEntryOptions.MaxTags = AbstractionsConstants.Limits.MaxTags`.
- Option default values live in the constants file too (for example the 50 ms scope timeout and the 0.2 maximum temperature in `ChatConstants`).
- Enforced by the test `Constants_Namespaces_Hold_Only_Non_Public_Types` and by the allowlist of non-public types (`D_*` test). Mutation testing ignores `**/Constants/*.cs`.
- Lists inside a constants file are written one entry per line, as the commit message notes.

## Consequences

- One place to review every default and limit.
- The engine commit changed no behaviour: "extracted constants with identical values".
- A constants file can get long (`ChatConstants.cs` is the largest). Nested classes keep it navigable. If a package grows past what one file can reasonably hold, the question is open; the rule today is one file.
- A new package needs its own `Constants/<Package>Constants.cs`, and the architecture tests must be told about it.
- Constants are `internal`, so a provider in another assembly cannot read them. That is intended: shared values belong in `Semdis.Abstractions` behind a public contract.

## Related

- [Engineering overview](../engineering/README.md#constants-what-the-rule-means-exactly)
- [ADR 0001](0001-namespaces-follow-folders.md), [ADR 0003](0003-public-types-behind-interfaces-with-base-classes.md)
- [Decisions index](README.md)
