# ADR 0003: Public types behind interfaces, with template base classes

**What this is:** the decision that public behaviour is exposed as interfaces (in an `Interfaces/` folder per package), implemented by unsealed classes, with abstract `<Concept>Base` template classes for extension points, and that `sealed` and `internal` are rare and listed. Read it before you add a public class.

- **Status:** Accepted. Recorded in git by commit `4762f2a` (2026-12-17). Amended by [ADR 0028](0028-the-store-seam-stays-experimental-until-the-1-0-candidate.md): the plug-ins of the in-memory engine stay experimental after 1.0 too.

## Context

After the first restructure, 39 types were `internal` and many classes were `sealed`. The owner's review asked why, and "where are the interfaces?". Semdis is meant to be extended: other databases, other vector indexes, other servers. Hidden or sealed types cannot be replaced, wrapped or mocked by someone building a provider.

## Decision

- **Interfaces** for every public service contract, one per file, in `Interfaces/` of each package, in namespace `<Assembly>.Interfaces`. Examples: `ISemdisCache`, `ISemdisStore`, `IVectorIndex`, `IEvictionPolicy` (Abstractions); `IQuestionNormalizerFactory` (InMemory); `IChatEligibilityPolicy` (Extensions.AI).
- **Public by default**, behind an interface. Classes are not sealed, so they can be derived from.
- **Abstract template base classes** for the main extension points, named `<Concept>Base`, each implementing its interface: `QuestionNormalizerBase`, `EvictionPolicyBase`, `ChatAdmissionPolicyBase`, `ChatEligibilityPolicyBase`, `ChatRequestFingerprinterBase`, `SemdisChatObserverBase`.
- **`sealed` only on value and result types**: `CacheEntry`, `CachedResponse`, `CacheScope` (plus exceptions and records, which are exempt, and the internal engine types `Partition` and `ExpiryTracker`).
- **`internal` only on** engine bookkeeping (`QuestionKey`, `EmbeddingValidator`, `Partition`, `ExpiryTracker`), the per-package constants classes, and the `[LoggerMessage]` holder `SemdisChatLog`. (Note, 2026-12-21: `EmbeddingValidator` is now a public static class in `Semdis.Abstractions.Embeddings`, so every store applies the same embedding checks, and it is on the allowlist of public static classes with real methods. See [ADR 0014](0014-async-store-contract.md).)
- **Data-only types** (options, `ChatRequestView`, dependency bags) stay public without an interface; each is listed with a reason in the test's allowlist.
- **No public static classes that do work.** Static helpers that did work became injectable services registered with `TryAdd`, so a user can replace them. The one exception is `ChatTags`, the telemetry name holder.
- Component interfaces carry `[Experimental("SEMDIS001")]` until 1.0, so the shape can still change.
- Enforced by `StructureRulesTests` (tests `A_*`, `B_*`, `C_*`, `D_*`, `F_*`) and the ArchUnit rules `Interfaces_Reside_In_Interfaces_Namespaces` and `Base_Classes_Are_Abstract`.

## Consequences

- Extension is possible without editing Semdis: implement the interface, or derive from the base class to inherit safe behaviour. See [extending](../extending/README.md).
- The public API surface is large (about 1,255 lines across the four `PublicAPI.Unshipped.txt` files when this was written). Every public member is a promise, so the API files and the structure tests act as the brake.
- Because classes are unsealed, a method that should not be overridden must be non-virtual; derived classes must keep the contract written in the interface documentation.
- Not every interface has a base class. Base classes exist where the owner's rule asked for one (the six above); others can be added when an extension point needs shared behaviour.
- The cache engine logic was not changed by this decision: engine files only got namespaces, extracted constants, unsealing and base-class overrides (commit message of `4762f2a`). See [ADR 0007](0007-core-engine-frozen-until-redesign.md).

## Related

- [Engineering overview](../engineering/README.md#the-owners-rules)
- [Components: abstractions](../components/abstractions/README.md)
- [ADR 0001](0001-namespaces-follow-folders.md), [ADR 0002](0002-constants-in-one-file-per-package.md)
- [Decisions index](README.md)
