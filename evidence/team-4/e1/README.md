# e1. The store conformance kit passes stores that serve wrong or deleted answers (defect)

Design page with diagram: `design.html`. Repro: `run.sh`.

## Problem
`Semdis.Testing` is the gate a third-party store has to pass. I took the repo's own reference provider
(`tests/Semdis.Testing.SampleProvider/SampleStore.cs`), added one-line mistakes a SQL or vector-database author can
easily make, and ran the shipped kit. All four broken stores pass it: 53 tests, 0 failed, the same result as the correct store.

| Mistake | What the application sees |
|---|---|
| Stores the raw vector, not the unit-length copy | An unrelated question (cosine 0.20, threshold 0.90) is a hit with similarity 1.00 |
| Upsert does not overwrite `tags` | `RemoveByTag("user:pat")` removes 0; the answer with Pat's phone number is still served |
| Upsert does not overwrite `expires_at` | An answer stored with a 1 hour TTL is served two days later |
| Expiry checked after `LIMIT 1` | An expired entry hides a live one: a false miss |

Why they slip through: every kit vector is already unit length (`src/Semdis.Testing/Conformance/SemdisStoreConformanceTests.cs:103-124`),
the replace test checks only the answer text (`.../SemdisStoreConformanceTests.Lookup.cs:83-95`), and no test has an expired
entry closer than a live one.

The contract these break is written down: "The store keeps a unit-length copy" and "replaces the entry"
(`docs/extending/storage-providers.md`, contract table).

## Controls
The correct reference store and `InMemoryStore` pass the four new tests. `PgVectorStore` also passed all 57
(53 + 4) against a local `pgvector/pgvector:pg16` container, run once by hand (class `ShippedPostgres`, `SEMDIS_PG`).
**No shipped store has these bugs.** The defect is in the kit.

## Proposal
Add the four tests in `KitTests/GapTests.cs` to the kit. They use only its protected helpers.

## Limits
The mistakes are injected on purpose; I did not survey real third-party stores (none are known). Not tested: MaxEntries
and MaxBytes behaviour on replace, or concurrent replace.
