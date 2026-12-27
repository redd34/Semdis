# ADR 0018: The two-step index is opt-in and exact

**What this is:** the decision to add a faster vector index to the in-memory store that gives exactly the answers of the flat scan, and to leave it off by default. Read it before you change `TwoStepVectorIndex`, add another index, or make this one the default.

- **Status:** Accepted. Making it the default is a separate, later decision.

## Context

A semantic lookup compares the question with every vector of its scope, so its time grows with the scope. The chat middleware gives a semantic lookup 50 ms and throws away a later answer. The engine itself is frozen ([ADR 0007](0007-core-engine-frozen-until-redesign.md)), but the index is a replaceable part.

A cache does not need the nearest few entries. It needs to know whether anything reaches the threshold, and thresholds are high, so most vectors can be ruled out from a small part of them.

## Decision

- **Exact, by construction.** `TwoStepVectorIndex` keeps a copy of each vector with one signed byte per dimension. From it, it computes the *most* a vector could score, never an estimate, and skips the vector only when that is below the limit. Survivors get the same full comparison as before. Slot and score are equal to the flat scan's, and the tests compare them exactly.
- **Opt-in** through `UseTwoStepIndex()`, with `Enabled`, `MinEntries` and `SliceDimensions` bound from configuration, so one server can go back to the flat scan without a code change.
- **Its memory counts.** `IVectorIndexFactory.EstimateBytesPerVector` reports it, with a default of 0 for existing factories, and the `Semdis` package adds it to any size estimator. `MaxBytes` stays an honest limit.
- **It falls back to the flat scan** where it cannot help: vectors under 192 or over about 25,000 dimensions, scopes under `MinEntries`, and processors without fast byte instructions.

Rejected: re-scoring only the best 16 compressed matches (expired or near-identical entries can push out the right one), an approximate graph (can miss matches, and removal is hard), and scanning on several threads (takes processor time from other requests).

## Consequences

- On an Apple M4 Max with real embeddings, a lookup over 29,000 vectors of 384 dimensions is about 6x to 12x faster at the median. See [benchmarks](../engineering/benchmarks.md#flat-scan-against-two-step-index).
- Vector memory grows by about a quarter, and storing a vector takes about 1 to 3 microseconds longer.
- On four x64 server processors it is 3x to 22x faster at the median and never slower at the 99th percentile, measured on 27 December 2026. The bar was at least 3x at the median and no slower at the 99th percentile. With their normal settings all four pass; [one case](../engineering/benchmarks.md#flat-scan-against-two-step-index) with the newer instructions switched off does not.
- There are four versions of the byte comparison to keep. A test compares each with a plain loop, on processors that have the instructions.

## Related

- [The design, with the measurements](../superpowers/specs/2026-12-22-two-step-search-design.md)
- [Indexes and algorithms](../extending/indexes-and-algorithms.md#the-two-step-index)
- [Configuration](../components/configuration/README.md#twostepindexoptions)
- [ADR 0031: an approximate graph for very large scopes](0031-hnsw-index-is-opt-in-and-keeps-its-graph-whole.md)
- [Decisions index](README.md)
