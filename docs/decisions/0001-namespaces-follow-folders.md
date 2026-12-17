# ADR 0001: Namespaces follow folders

**What this is:** the decision that a type's namespace always equals its assembly name plus its folder path, and the reasons for it. Read it if you wonder why there is no single flat `Semdis` namespace, or before you move a file.

- **Status:** Accepted. Recorded in git by commit `4762f2a` (2026-12-17), which applied the owner's review feedback on the first restructure.

## Context

The first restructure (commit `6c3f0ac`, 2026-12-16) split the code into packages, but many types stayed in one broad `Semdis` namespace. The owner's review said that everything cannot sit under one namespace and that the namespace must follow the folder. A flat namespace makes it hard to see where a type lives, and as the code grows (stores, indexes, chat middleware) it invites name clashes and tangled dependencies.

## Decision

- The namespace of a type is the assembly name plus the folder path under the project. Example: `src/Semdis.InMemory/Matching/QuestionKey.cs` is in `Semdis.InMemory.Matching`.
- File-scoped namespaces everywhere.
- **One deliberate exception family:** the three registration extension files keep `Microsoft.Extensions.*` namespaces so `AddSemdis`, `AddSemdisChat` and `UseSemdis` show up without an extra `using`. This is the normal .NET discoverability convention. Each file carries a commented `#pragma warning disable IDE0130`.
- The rule is enforced, not requested: `IDE0130` is an **error** in `.globalconfig`, `dotnet_style_namespace_match_folder = true` in `.editorconfig`, and the test `E_Namespaces_Start_With_The_Assembly_Name` checks every type, with a small allowlist for the exception files (and a test that fails if the allowlist goes stale).

## Consequences

- Finding a type is mechanical: namespace to folder and back.
- Moving a file means changing its namespace and every `using` of it. This is why the restructure touched so many files.
- A public type's namespace is part of the public API, so a move shows up in `PublicAPI.Unshipped.txt` and is a breaking change after the first release.
- Interfaces get their own `Interfaces` namespace per package, which follows from this rule and from [ADR 0003](0003-public-types-behind-interfaces-with-base-classes.md).
- New packages (planned store providers, a server) must follow the same rule from day one.

## Related

- [Engineering overview](../engineering/README.md#the-owners-rules)
- `.editorconfig`, `.globalconfig`, `tests/Semdis.Architecture.Tests/StructureRulesTests.cs`
- [Decisions index](README.md)
