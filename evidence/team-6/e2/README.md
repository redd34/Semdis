# Say why a lookup missed, and what a lower threshold would have found

Kind: idea. Size: M. The first step needs no engine change; a bounded cache needs a small one (ADR 0007 decision).

## Problem
A miss is only a count. A team cannot tell "nothing is stored in this scope" from "the best match was 0.89 and the bar is 0.90",
and cannot see what another threshold would do to their own traffic. The owner's tracker has "miss reasons" as one line.

## Who it affects
Everyone tuning a threshold, with `ISemdisCache` or the chat middleware.

## Proposal
On a semantic miss, count `semdis.cache.misses` with `semdis.reason`:
- `empty_scope`: nothing was stored in this scope since start (up to 10,000 scope fingerprints remembered);
- `below_threshold`, with `semdis.similarity.band` (0.02 wide, from 0.70);
- `not_found`: the scope was written to, but no live entry matches at any score (expired, evicted, removed, vetoed by a match guard).
The dashboard gets one `PANELS` entry (`change.patch`, 6 lines; `panel.png` shows it). Numbers only, so ADR 0017 holds.

## Evidence (`run.sh`)
2,982 real QQP questions, all-MiniLM-L6-v2, through a DI cache with PR 44's dashboard at 0.90. Read back from `/semdis/feed`:
2,671 misses explained, equal to the feed's semantic miss count. Prediction against a real rerun:

| threshold | predicted hits | real hits |
|---|---|---|
| 0.86 | 464 | 461 |
| 0.80 | 690 | 676 |

A hit found is not a hit that is right: this says how many more, not how many are wrong. Entry e3 covers that.

## Design
The spike is an `ISemdisStoreDecorator` using only public API (`app/ExplainMisses.cs`): on a miss it calls `FindSimilarAsync`
again with threshold 0.000001. It must be registered before `AddSemdisDashboard()` so `MeteredStore` stays outside and the second
search is not counted as a lookup. The real change would live in `MeteredStore` (`src/Semdis/Telemetry/MeteredStore.cs:229`).

## The catch, shown by the spike
The second search goes through `RecordHit` (`src/Semdis.InMemory/InMemoryStore.cs:697`), so a near miss marks its best entry as
used and changes what a full cache evicts (kept B,C,D without it; A,C,D with it). So:
1. ship it opt-in and say so, or sample only some misses;
2. better: add a read that does not mark to the engine. That is an ADR 0007 decision.

## Public API
`ISemdisBuilder.AddMetrics(o => o.ExplainMisses = true)` (or a sample rate). With the engine step, one optional store
interface, for example `ISemdisNearestProbe.PeekSimilarAsync(scope, embedding)`.

## Risks
- A miss costs a second search (twice the scan in memory, a second query on PostgreSQL). Unmeasured: `./run.sh --measure`.
- The breakdown panel sorts by count, not by band. An ordered "what-if" chart would need a new widget.
- Exact-only traffic and failed embeddings are not explained.

## First step
The counter in `MeteredStore` behind the option, plus the `PANELS` entry.

## Not tested
PostgreSQL store, concurrency, a match guard, the chat middleware path (it calls the same store method).
Timing numbers that the dashboard itself shows while the spike runs mean nothing and are not quoted.
