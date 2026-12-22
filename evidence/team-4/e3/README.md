# e3. A conformance kit for vector indexes (idea)

Design page with diagram: `design.html`. Spike: `run.sh`.

## Problem
`IVectorIndex` is a public seam with subtle rules (swap-with-last on remove, divide by the query norm, skip expired
slots). The store only checks that the slot is in range, not expired and at or above the threshold
(`src/Semdis.InMemory/InMemoryStore.cs:470-478`), so a wrong slot is served as a normal hit. An index author has no kit:
the guide says to copy a test from the repo's own test project (`docs/extending/indexes-and-algorithms.md`).

I wrote a small third-party index with four one-line mistakes and ran the shipped **store** kit over
`InMemoryStore` with each: all four pass all 53 tests. With the swap mistake, asking about the password returns
"Account closed." at similarity 1.00.

## Proposal
`Semdis.Testing.Conformance.VectorIndexConformanceTests`: random add, replace, remove and clear, every answer compared with
brute force. The author writes:

```csharp
public sealed class MyIndexTests : VectorIndexConformanceTests
{
    protected override IVectorIndexFactory CreateFactory() => new MyIndexFactory();
    // protected override int Dimensions => 256; protected override int InitialEntries => 400; // size-switching indexes
}
```

The spike (`Spike/VectorIndexConformanceTests.cs`, Abstractions types only) passes both shipped indexes and a correct
third-party index, and fails all four mistakes.

## What is already planned
The guide lists a "recall test harness for approximate indexes" as not built. This is different: an exact contract check.
An approximate index would need a virtual recall floor in place of the last assertion; I did not build that.
Also not covered: thread safety of concurrent searches, `EstimateBytesPerVector`, and eviction policies (see e2).
The tracker item "kit outside xUnit" would apply here too.
