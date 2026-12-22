# An exact cache hit can wait for another caller's full semantic scan

**Kind:** defect. **Size:** S. **Needs an engine decision (ADR 0007):** yes for the code fix, no for the docs fix.

## Problem
The docs promise that lookups never wait for each other:
`README.md:455-456`, `docs/components/cache-engine/README.md:91`, `src/Semdis.InMemory/InMemoryStore.cs:48-49`.

That holds only while nobody writes. `FindExact` takes the partition's `ReaderWriterLockSlim` read lock
(`InMemoryStore.cs`, `LookupExact` and `FindExactSlow`), the same lock `FindSimilar` holds for its whole scan.
.NET's lock stops new readers once a writer is waiting. So: one long semantic lookup, then one `Store` in that
scope, and every later lookup in the scope (exact hits too) waits for the first scan to end.

## Who it affects
In-memory users with a large, busy scope (single-tenant apps put everything in one scope) or a slow `IMatchGuard`,
which runs under the same lock. An exact hit, normally a dictionary read, inherits the length of a scan.
`FindExactAsync` is synchronous, so the waiting caller's thread is blocked.

## Evidence
`./run.sh` uses only public API. A guard holds one semantic lookup inside the lock.
- control, no writer: exact lookup in the same scope finishes
- one writer waiting: exact lookup in the same scope does not finish
- control, same moment, other scope: finishes
- with `change.patch`: the same-scope exact lookup finishes

The 2-second waits only detect "stuck". Nothing is timed.
With the patch applied, `Semdis.InMemory.Tests` gave 546 total, 0 failed, 3 skipped; `Semdis.Tests` 137 total, 0 failed.

## Proposal
`change.patch` (2 files, about 20 changed lines): each partition keeps a `ConcurrentDictionary` from canonical key to entry,
kept in step by writers under the write lock. `FindExact` reads it without the partition lock.
If the engine stays frozen: change the three doc sentences to "lookups do not wait for each other unless a write is pending".

## Public API impact
None.

## Risks
- One more dictionary node per entry (a few dozen bytes), not counted by `DefaultSizeEstimator`. Not measured.
- `IEvictionPolicy.OnAccessed` would be called for exact hits without the read lock. The engine comment says it runs
  under it, so that text changes. Only policies with `ObservesAccess` are affected.
- An exact lookup that overlaps `RemoveByTag` can see it half done. Calls that start after it returns are not affected.
- Semantic lookups still wait behind a pending writer. Fixing that is redesign work (snapshot reads).

## Smallest first step
Correct the three sentences now. Take the patch as an engine exception with a test like the repro.

## Speed claim (unmeasured)
In a large scope with concurrent semantic lookups and writes, the patch removes the scan-length tail from exact
lookups. `./run.sh measure` prints p50/p99/max with and without a writer, before and after. Run it alone.

## Not tested
Linux or x64; a stress test of the patch beyond the existing suite; how often real traffic lines up this way.
