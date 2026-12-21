# Changelog

All notable changes to this project are written here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/) (see [STABILITY.md](STABILITY.md) for what that means before 1.0).

## [Unreleased]

### Added

- `eval/Semdis.Eval`: a threshold evaluation harness that runs a real embedding model (all-MiniLM-L6-v2 or bge-small-en-v1.5, in process with ONNX Runtime) over Quora Question Pairs through the cache, and the [choosing a threshold](docs/guides/choosing-a-threshold.md) guide with its measured results. Not packed, never run in CI.

## [0.1.0-preview.1] - 2026-12-21

First preview. Nothing is guaranteed to stay the same; see [STABILITY.md](STABILITY.md).

### Added

- In-memory store (`InMemoryStore`) with exact matching (normalized by default) and semantic matching by cosine similarity, strictly inside an explicit scope.
- Scopes: tenant, authorization scope, knowledge revision, request context, embedding model and dimensions, with a stable SHA-256 fingerprint.
- Expiry (default and per-entry lifetimes), entry and byte limits, second-chance (CLOCK) eviction, removal by id, tag or scope, and a scope version token that rejects late answers.
- `SemdisCache` facade with scope handles: `GetAsync`, `SetAsync`, `GetOrCreateAsync`, `RemoveAsync`, `RemoveByTagAsync`, `InvalidateScopeAsync`.
- `CacheEntryOptions.Validate`: checks tags and time to live with the store's own exceptions and messages. `SetAsync` and `GetOrCreateAsync` call it before embedding or calling the factory, so invalid options throw before any paid work, even on what would be an exact hit.
- `ISemdisStore.Remove(CacheScope, Guid)`: removes an entry only if it belongs to the scope. The scope handle's `RemoveAsync` uses it, so a handle for one tenant can no longer remove another tenant's entry by id.
- Dependency injection (`AddSemdis`): named caches, settings layered from configuration and code, startup validation.
- Embedding support through `Microsoft.Extensions.AI` generators, including keyed generators and custom embedders.
- `IChatClient` middleware (`UseSemdis`, `AddSemdisChat`) in Observe mode: measures would-be hits without changing any answer; bypass rules, request fingerprinting, scope resolvers, per-stage timeouts and streaming support.
- Opt-in Serve mode for the chat middleware (`SemdisChatMode.Serve`): a hit returns the cached answer without calling the provider; a miss, timeout, ineligible request or cache failure calls the provider exactly once and stores the answer like Observe. Observe stays the default. The probe and an optional hit verifier share one `TotalPreProviderBudget`.
- `ServeSimilarityThreshold` on the chat options: in Serve mode a semantic hit is served only at or above this similarity (default off). Below it the provider is called once and the outcome is `HitRejected` with code `below_serve_threshold`. Exact hits are not affected. When the middleware can read the cache's own similarity threshold (a cache with engine access), a lower value is refused.
- Hit verifier (`IChatHitVerifier`, `ChatHitVerifierBase`, `UseHitVerifier`, `Timeouts.Verifier`): a last check on every hit before it is served. Reject, exception and timeout all fail closed to a provider call.
- Served responses are built by `IChatReplayFactory` (default `ChatReplayFactory`) and marked with `semdis.served` in `AdditionalProperties`; streaming replays a cached answer in chunks of `ReplayChunkChars`.
- New outcome kinds `ServedExact`, `ServedSemantic` and `HitRejected` (with `ChatCacheOutcome.RejectionCode`), and `OnServed` / `OnHitRejected` on `SemdisChatObserverBase`.
- Store factory (`ISemdisStoreFactory`, `SemdisStoreFactoryBase`, `UseStore` on the cache builder) and `StoreCapabilities`: each cache picks its store through a factory, and a store that lacks a capability the cache's settings need fails at startup. Marked `[Experimental("SEMDIS001")]`. The in-memory store stays the default.
- `Semdis.Testing`: a store conformance kit (`SemdisStoreConformanceTests`), an abstract xUnit v3 test class a store provider derives from to check its store against the `ISemdisStore` contract.
- Telemetry: a `Semdis` meter and activity source, and structured logs with no question text by default.
- Component interfaces for extending the engine (vector index, question normalizer, eviction policy, size estimator, match guard), marked `[Experimental("SEMDIS001")]`.
- Quality gate: analyzers as errors, public API tracking, tests with coverage, architecture tests, CodeQL, and a local `eng/lint.sh`.
- Project documentation in `docs/`.
- Versions come from git tags (MinVer). See [releasing](docs/engineering/releasing.md).
- Release workflow that publishes to NuGet with trusted publishing, and a package check (`eng/verify-packages.sh`).
- `CONTRIBUTING.md`, `SECURITY.md`, `STABILITY.md`, issue forms and a pull request template.
- Offline quickstart sample, a privacy and data isolation guide, a roadmap and a benchmark project.

[Unreleased]: https://github.com/redd34/Semdis/compare/v0.1.0-preview.1...HEAD
[0.1.0-preview.1]: https://github.com/redd34/Semdis/releases/tag/v0.1.0-preview.1
