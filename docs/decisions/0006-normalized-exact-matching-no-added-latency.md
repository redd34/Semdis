# ADR 0006: Normalized exact matching must not add latency

**What this is:** the decision that the default exact match ignores harmless text differences (spacing, Unicode form) but costs nothing extra for text that is already clean. Read it before you change a normalizer or the exact lookup path.

- **Status:** Accepted. The normalizer arrived with the component split in `6c3f0ac` (2026-12-16). Phase 1 (`7569e69`) states the performance goal: lookups "stay allocation-free for ordinary text". Amended by [ADR 0019](0019-multi-line-text-keeps-its-layout.md) (proposed): text on several lines keeps its line breaks and indentation.

## Context

Exact matching is the cheapest and safest cache hit: no embedding call, no similarity guess. But raw ordinal comparison misses "How do I return  an item?" (two spaces) or a question typed with a decomposed accent. Normalizing fixes this, but a normalizer that allocates a new string on every lookup would slow the hottest path in the library.

## Decision

- Default `ExactMatchMode.Normalized`: trim, collapse white-space runs to one space, apply Unicode NFC, compare ordinally; letter case still matters. [ADR 0019](0019-multi-line-text-keeps-its-layout.md) limits the collapsing to text on one line. Other modes: `NormalizedIgnoreCase` and `Ordinal` (exactly as supplied). Source: `src/Semdis.Abstractions/Matching/ExactMatchMode.cs`.
- `IQuestionNormalizer` has a three-method contract designed for speed: `IsCanonical(span)` (is the text already clean?), `Canonicalize(string)` (reuse the same string if clean) and `CanonicalizeInto(span, buffer)` (write into a caller buffer). Its documentation requires implementations to be thread-safe and **allocation-free for text that is already canonical**.
- `InMemoryStore.FindExact` checks `IsCanonical` first and looks the original string up directly. Only text that needs work takes the slow path, which uses a stack buffer (or a pooled array for long text) instead of allocating.
- The key comparer must implement `IAlternateEqualityComparer<ReadOnlySpan<char>, string>`, so lookups by span need no string.
- Letter case still matters by default (as the enum documents). Ignoring case is an explicit mode, `NormalizedIgnoreCase`.
- Tests pin it: `NormalizedExactTests` (variants match, distinct questions stay apart, original text is preserved on the entry), and `ComponentAllocationTests` asserts zero bytes allocated across exact and similar lookups even with a custom normalizer plugged in.

## Consequences

- Hot-path cost of normalization is a scan for "is this already clean?", not an allocation.
- Anyone writing a normalizer (derive `QuestionNormalizerBase`) takes on the allocation-free rule. The allocation tests exist to catch a violation.
- Text that needs real normalization pays for it; that is accepted.
- The engine's banned-API list forbids LINQ, `Task.Run` and `ReaderWriterLock` in `Semdis.InMemory` for the same reason: keep the hot path predictable.
- A different normalization (stemming, stop words, case folding by default) would be a new normalizer, not a change to this one. Whether to offer one is not decided.

## Related

- [Components: cache engine](../components/cache-engine/README.md)
- [Testing: allocation tests](../engineering/testing.md#allocation)
- [ADR 0007](0007-core-engine-frozen-until-redesign.md)
- [Decisions index](README.md)
