# ADR 0029: The in-memory engine is the default and can be left out

**What this is:** the decision to keep `Semdis.InMemory` as a dependency of `Semdis`, and to support applications that leave it out with NuGet's own setting. Read it before you move the default store, split the `Semdis` package, or use a type of the engine somewhere else in `Semdis`.

- **Status:** Accepted.

## Context

`Semdis` references `Semdis.InMemory`, because the default store factory builds an `InMemoryStore` ([ADR 0011](0011-store-factory-and-capabilities.md)). So an application that keeps every cache in a database still gets the engine. Issue #32 asks whether the default should move out, and what `AddSemdis()` then does when no store is chosen.

The two groups want different things. Someone who tries Semdis wants one package and a cache that works. Someone who runs only on a database wants no code in the output that is never used. The cost for the second group is small: the package is about 60 KB, and it brings no other dependency, because `Semdis.Abstractions` needs `System.Numerics.Tensors` too.

.NET loads an assembly when it first compiles a method that uses it. A cache on a database store never reaches such a method, so it already worked without `Semdis.InMemory.dll`. But nothing checked that, and a cache that did need the engine failed with a bare `FileNotFoundException`.

## Decision

- **The default stays.** Installing `Semdis` and calling `AddSemdis()` with no store uses the in-memory store.
- **An application leaves the engine out with NuGet's own switch,** one line in its project file:

  ```xml
  <PackageReference Include="Semdis.InMemory" Version="..." ExcludeAssets="all" PrivateAssets="all" />
  ```

- **A missing engine is a clear error.** `InMemoryStoreFactory` turns the failure to load `Semdis.InMemory`, and no other missing file, into an `InvalidOperationException` that names the cache and both remedies: choose a store with `UseStore`, or remove the exclusion. The startup check reports it like every other composition error. The code that uses the engine is in a method of its own that is never inlined, so that the load happens inside the `try` block.
- **A test project runs without the engine.** The output of `tests/Semdis.NoInMemory.Tests` has no `Semdis.InMemory.dll`. It uses the SQLite store through `AddSemdis`, `SemdisCache.Create` and the chat middleware, with every opt-in feature of `AddSemdis` on.

Rejected:

- **Moving the default to another package.** `AddSemdis()` with no store would fail, or every new user would need a second package for the first example to work.
- **A lean core package beside a `Semdis` package that adds the engine.** Two packages would offer the same entry point, and every type of `Semdis` would move to a package with another name, to save about 60 KB.
- **An MSBuild property of our own.** NuGet already has the switch, it is documented, and it needs no build files in our package.

## Consequences

- Nothing changes for applications that do not add the line.
- In `Semdis`, only `InMemoryStoreFactory`, `UseTwoStepIndex` and `UseHnswIndex` may use types of the engine. Without the engine, a call to `UseTwoStepIndex` or `UseHnswIndex` does not compile, because its options type is missing. A library that was compiled with such a call fails with `FileNotFoundException` when it makes it.
- The application must name the version of `Semdis.InMemory` and keep it equal to that of `Semdis`.
- The test project takes its references from the solution, not from packages. There the same result needs `Private="false"` on the project reference, so the NuGet line itself is not tested in CI.

## Related

- [Hosting and DI: leave out the in-memory engine](../components/hosting-and-di/README.md#leave-out-the-in-memory-engine)
- [Storage providers](../extending/storage-providers.md)
- [Testing](../engineering/testing.md)
- [ADR 0011: store factory and capability flags](0011-store-factory-and-capabilities.md)
- [Decisions index](README.md)
