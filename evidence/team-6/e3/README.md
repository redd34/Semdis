# Record real traffic, replay it at other thresholds, label what matched

Kind: idea. Size: M. No engine change.

## Problem
The threshold guide says "Run Observe mode, collect question pairs that would have hit, label a few hundred by hand ... pass them
with `--data`" (`docs/guides/choosing-a-threshold.md:152`). Nothing collects them. `ChatCacheOutcome` has the new question (only
with `CaptureText`) and `MatchedEntryId`, not the stored question, and `ISemdisStore` has no lookup by id. The harness is not
packed, and for a hosted embedding model the guide says to edit its `Program.cs` (`:154`).

## Who it affects
Every team choosing a threshold for its own questions and model.

## Proposal
A small package (working name `Semdis.Tuning`) built on the store seam:
1. `RecordTrafficDecorator` appends (scope fingerprint, question) on every exact lookup.
2. `Replay.RunAsync(trace, yourGenerator, threshold)` runs the trace through an empty cache.
3. `Replay.ToLabel` writes the matched pairs in the TSV the harness already reads; a person fills `is_duplicate`.
4. A table per threshold: calls saved, wrong share, and a 95% upper bound.
Later, a `dotnet tool` around it (the tracker's "tool to replay traffic").

## Evidence (`run.sh`)
2,000 requests through a live DI cache at 0.95: 112 hits, 2,000 lines recorded. Replay at 0.95 gives 112 hits (control).
Replay from 0.80 to 0.97 gives 454 down to 66 hits; 467 pairs to label, all loaded by the harness's `QuestionPairs.Read`.
The dataset's labels stand in for the person. They are noisy (both sample "wrong" rows are plainly duplicates) and a pair with no
label counts as wrong, so the wrong column here is pessimistic and says nothing about model accuracy.

## Public API
```csharp
services.AddSingleton<ISemdisStoreDecorator>(new RecordTrafficDecorator(File.AppendText("traffic.tsv")));
// later, offline
ReplayResult r = await Replay.RunAsync(File.ReadLines("traffic.tsv"), myGenerator, 0.90f);
string tsv = Replay.ToLabel([r], hit => "");   // fill is_duplicate by hand
```

## Risks
- The file holds real questions. It must be opt-in, stay local, and be kept out of the dashboard; the privacy guide needs a section.
- Captured pairs all scored above the lowest replayed threshold, so the harness's "recall" column is not recall on such a file
  (it shows 100% at 0.80). The package's own table must be used, or the harness told about the floor.
- The trace has no timestamps: TTL, eviction and invalidation are not replayed. A hit verifier is not replayed.
- The recorder writes synchronously under a lock; a real one needs a queue. Cost unmeasured.

## First step
The recorder and `ToLabel`, with a test that replay at the live threshold gives the live hit count.

## Not tested
The chat middleware path, PostgreSQL, traces with several scopes (the code keeps them apart; the demo has one).
