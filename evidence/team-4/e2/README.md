# e2. A custom eviction policy keeps removed answers in memory, including the one in the docs (defect)

Design page with diagram: `design.html`. Repro: `run.sh`. Proposed fix: `change.patch` (Semdis.Abstractions only).

## Problem
`ClockEvictionPolicy` frees a removed entry at once because it queues an internal "box" the store empties
(`src/Semdis.Abstractions/Results/CacheEntry.cs:174-183`, `internal`; `src/Semdis.InMemory/Eviction/ClockEvictionPolicy.cs:44-55`).
A third-party policy cannot reach it. It holds the `CacheEntry`, and `IEvictionPolicy` has no removal notice.
`Compact()` is called only when the application calls `CompactAsync`.

The sample `FifoEvictionPolicy` in `docs/extending/indexes-and-algorithms.md` (copied unchanged) then grows without limit:
100 live questions, each refreshed 200 times: the store reports 1.0 MB, the policy tracks 20,000 entries and about
200 MB stays on the heap. Removed entries do not count towards `MaxEntries` or `MaxBytes`, so no limit stops it.
After `RemoveScope`, the removed answer is still reachable in memory. With the shipped policy neither happens.

## What is already said, and what is new
`CHANGELOG.md:41` says custom policies "should drop removed entries themselves", and the guide's member table says to keep the
backlog small. New: the guide's own sample does not, and a third party **cannot** drop a removed entry at removal time.
The best public-API fix (`SelfCompactingFifo.cs`) bounds memory but `RemoveScope` data stays until the next rebuild.

## Proposal
1. Fix the docs sample (rebuild in `OnAdded` when `Length > 2 * liveCount + slack`).
2. Add `CacheEntry.GetHandle()`, a read-only handle that goes empty on removal (`change.patch`, 18 lines, no engine change).
3. Optionally a `QueueEvictionPolicyBase` that does both, so authors write only the ordering rule.

## Limits
`GetHandle` is new public API on a type outside the experimental set; it could be marked `[Experimental]`.
It reads the box the store creates in memory; a database store has no use for it. Memory figures are live heap bytes
(heap size minus fragmentation), not timings.
