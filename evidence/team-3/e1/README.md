# Observe mode never shows you which cached question matched

**Kind:** defect. **Size:** S. **Engine change:** none (Semdis.Extensions.AI only).

**Problem.** The documented way to pick a threshold is to run Observe mode and read the matched pairs by hand
(`README.md:67`; `docs/guides/choosing-a-threshold.md:152`: "collect question pairs that would have hit, label a few hundred").
An observer gets the incoming question (`CaptureText`) and a GUID (`src/Semdis.Extensions.AI/Observation/ChatCacheOutcome.cs:35`, `:77`).
The cached question is not on the outcome, in Trace logs or in activity tags, and no public call reads an entry by id.
So there is no pair to read. The middleware holds the matched entry (`Runtime/ChatProbeRunner.cs:237`) and copies only its id
(`Runtime/ObserveSession.cs:520`).

**Who.** Every team following the recommended path from Observe to Serve, before they let a cached answer reach a user.

**Run.** `./run.sh`: A published preview.2, B current source with two controls, C current source plus `change.patch`.

**Workarounds that exist (tried or read, so you can judge the severity).**
- `IMatchGuard` that records `entry.Id -> entry.Question` and accepts everything (tried, control B). It is experimental (SEMDIS001),
  in-memory only, sees semantic candidates only, and you must bound the dictionary yourself.
- Serve mode with a verifier that rejects everything sees both questions (the accepting form is control B). Not tried as a rejecting
  shadow mode. It is Serve mode, so the probe runs before the provider and adds latency.
- On PostgreSQL you could query the store's table by id (not tried).

None of these is documented, and none is "read a sample of the matched pairs".

**Proposal.** `ChatCacheOutcome.MatchedQuestion`, filled for would-hit, served and rejected outcomes, only when `CaptureText` is on, cut to
`MaxCapturedChars`. No new privacy switch and nothing added to logs or tags.

```csharp
chat.Configure(o => o.CaptureText = true).AddObserver(new PairLog());   // inside AddSemdisChat

sealed class PairLog : SemdisChatObserverBase
{
    protected override void OnWouldHit(in ChatCacheOutcome o) =>
        File.AppendAllText("pairs.tsv", $"{o.MatchedQuestion}\t{o.Question}\t{o.Similarity}\n");
}
```

(This observer is `PairLog.cs`; `run.sh` C compiles it against the patched source.)

**Risks.** Captured text now includes an earlier user's question from the same scope. A newline or tab in a question must be escaped by the app.
Teams who need the pairs for `eval/Semdis.Eval --data` still label them themselves.

**First step.** Apply `change.patch` (17 lines, includes the PublicAPI entry), add one parametrised test and one sentence in the guide.

**Not tested.** Streaming, the HitRejected path, the PostgreSQL store, the analyzer build of the patched project inside `run.sh`
(analyzers are off there; a Release build of the patched package in the worktree had 0 errors).
