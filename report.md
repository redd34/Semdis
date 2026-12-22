# Semdis hackathon report, 22 December 2026

Open `site/index.html` for the scoreboard and the design pages. This file is the full record.

**Result:** 6 teams, 17 entries, 2 blind judges. 16 distinct entries (two teams found the same defect), 15 accepted, 1 rejected: 9 confirmed defects and 6 working ideas. All repros were run by the team, by both judges, and once more by me.

## 1. Ranked table

Scores are the average of evidence, user value, fit with the goal and value for effort, each out of 10.

| # | Entry | Title | Type | Size | Judge 1 | Judge 2 | Average | Final call |
|---|---|---|---|---|---|---|---|---|
| 1 | t3-e3 | README quickstart does not compile | defect | S | 8.25 | 9.00 | 8.62 | Fix now |
| 2 | t3-e1 | Observe never shows which cached question matched | defect | S | 8.50 | 8.50 | 8.50 | Fix now |
| 3 | t1-e1 + t5-e3 | A wrong chat answer cannot be removed | defect | S | 8.50 | 8.25 | 8.38 | Fix now, you choose how |
| 4 | t3-e2 | One-line setup throws with OpenAI and Ollama | defect | S | 8.00 | 8.50 | 8.25 | Fix now |
| 5 | t4-e1 | Conformance kit passes stores that serve purged answers | defect | S | 8.50 | 7.25 | 7.88 | Fix now |
| 6 | t6-e1 | Name the request field that splits the chat cache | idea | S | 7.25 | 8.25 | 7.75 | Idea 2 |
| 7 | t5-e1 | Semantic Kernel calls never hit the cache | defect | S | 7.00 | 7.75 | 7.38 | Fix next |
| 8 | t6-e2 | Say why a lookup missed | idea | M | 6.50 | 7.50 | 7.00 | Idea 3, redesigned |
| 9 | t1-e2 | Code that differs only in indentation is an exact hit | defect | S | 7.00 | 6.50 | 6.75 | Fix, needs your yes |
| 10 | t6-e3 | Record traffic, replay it at other thresholds | idea | M | 6.00 | 7.50 | 6.75 | Later |
| 11 | t2-e2 | PostgreSQL: keep vectors in the row | idea | S | 5.75 | 7.00 | 6.38 | Idea 1, build first |
| 12 | t2-e1 | An exact hit can wait for another caller's scan | defect | S | 6.25 | 6.25 | 6.25 | Correct the docs now |
| 13 | t4-e2 | Docs sample eviction policy leaks removed answers | defect | S | 6.50 | 6.00 | 6.25 | Fix the docs only |
| 14 | t4-e3 | Conformance kit for vector indexes | idea | S | 6.25 | 5.75 | 6.00 | Later |
| 15 | t5-e2 | OpenAI-compatible gateway | idea | M | 6.00 | 5.25 | 5.62 | Not now |
| 16 | t1-e3 | Paid answer lost when the caller cancels | defect | S | 5.00 | 4.50 | 4.75 | Rejected |

**Where the judges disagreed**
- **t1-e1 and t5-e3** are the same defect. Judge 1 kept t1-e1 as the tighter one; judge 2 kept t5-e3 because it also covers per-request tags. It is counted once, with the score each judge gave the copy they kept.
- **t6-e3** (1.5 apart): judge 2 wants to tune on real traffic; judge 1 sees a new package that stores real questions.
- **t4-e1** and **t2-e2** (1.25 apart each): judge 1 values the kit tests more, because every future store depends on them. On PostgreSQL storage judge 1 feared a slowdown at 1,536 dimensions; my measurement did not show one.
- **t6-e1** and **t6-e2** (1.0 apart): judge 2 scored both higher.

## 2. Final checks, entry by entry

- **t3-e3 README quickstart does not compile** (Fix now): Built it from an empty project against preview.2: CS0234, as reported. With the missing file and using directive it prints the expected line.
- **t3-e1 Observe never shows which cached question matched** (Fix now): Confirmed on preview.2 and on main. The 17-line patch reports the matched question, and nothing when CaptureText is off.
- **t1-e1 A wrong chat answer cannot be removed** (Fix now, you choose how): Confirmed, and I tried the fix: with the scope on the outcome, RemoveAsync works and the next request gets the corrected answer. But the source says the scope is left out of the outcome deliberately, which neither the team nor the judges mentioned. So this needs your decision. Team 5 found the same defect (t5-e3).
- **t3-e2 One-line setup throws with OpenAI and Ollama** (Fix now): Confirmed with both real adapters, with no request sent. Create(name, configure) already accepts the vector size, so a better message and a README line fix most of it.
- **t4-e1 Conformance kit passes stores that serve purged answers** (Fix now): Confirmed: four broken stores pass all 53 tests, and each new test catches one. Worth doing before the next database store is written.
- **t6-e1 Name the request field that splits the chat cache** (Idea 2): The spike works: a clock in the system prompt takes hits from 49 of 49 to 0 of 49, and the counter names system.text. The warning itself is not built yet.
- **t5-e1 Semantic Kernel calls never hit the cache** (Fix next): Confirmed for all three ways of passing a Kernel. Start with the one-line warning; the adapter can follow.
- **t6-e2 Say why a lookup missed** (Idea 3, redesigned): The team's benchmark was wrong: its probe hit, so the second search never ran. With a real miss, the cost doubles, from 11 to 24 ms at 100,000 entries. Explaining a sample of misses keeps most of the value for little cost.
- **t1-e2 Code that differs only in indentation is an exact hit** (Fix, needs your yes): Confirmed, even with the strictest Serve threshold. Collapsing white space was chosen in ADR 0006, so changing it is your decision.
- **t6-e3 Record traffic, replay it at other thresholds** (Later): The spike works, and replay matches the live hit count (112). Fixing t3-e1 first gives teams the matched pairs without a new package.
- **t2-e2 PostgreSQL: keep vectors in the row** (Idea 1, build first): I measured it after judging: about 3 to 5 times faster lookups in all four setups, and no visible change in write time. Judge 1 feared a slowdown at 1,536 dimensions; it was 3.1 times faster.
- **t2-e1 An exact hit can wait for another caller's scan** (Correct the docs now): Measured: with a writer active, p99 was 0.4 and 6.9 ms in two runs, and under 0.01 ms with the patch. The patch changes the frozen engine and an eviction rule, so it should wait for the redesign.
- **t4-e2 Docs sample eviction policy leaks removed answers** (Fix the docs only): The leak is real: 200 MB held for a 1 MB cache. The proposed new API is not needed: judge 1's version with WeakReference uses today's public API and leaks nothing. I ran it.
- **t4-e3 Conformance kit for vector indexes** (Later): The spike works. Few people write an index today, and the interface is still experimental.
- **t5-e2 OpenAI-compatible gateway** (Not now): The demo works, but fields it does not translate are dropped, and most SDK calls leave out temperature, which Semdis bypasses by default. In practice this is a large, permanent commitment.
- **t1-e3 Paid answer lost when the caller cancels** (Rejected): The behaviour is real, but it is documented and tested: your own cancellation token cancels the request. Both judges rejected it.

## 3. Measurements

Run one at a time after judging, on an Apple silicon Mac. Other programs of the owner were running, so the ratios are more reliable than the exact values.

**PostgreSQL semantic lookup** (t2-e2; pgvector 1.0.0 on PostgreSQL 18, default settings, one client, the store's own query, median of 3 interleaved rounds of 2 s):

| Entries in the scope | Dimensions | Today | STORAGE MAIN | Ratio |
|---|---|---|---|---|
| 10,000 | 384 | 13.1 ms | 2.8 ms | 4.7 |
| 2,000 | 384 | 2.9 ms | 1.0 ms | 2.9 |
| 10,000 | 1,536 | 18.9 ms | 6.1 ms | 3.1 |
| 2,000 | 1,536 | 5.4 ms | 1.8 ms | 2.9 |

A single insert took 0.14 to 0.19 ms either way. Not tested: data larger than memory, cold cache, vacuum, the HNSW path, x64.

**Exact lookup while two threads scan and one writes** (t2-e1; 50,000 entries, 768 dimensions, two runs each): p99 0.40 and 6.93 ms before, 0.005 and 0.004 ms with the patch. Worst case 42 ms before, 0.43 ms with the patch.

**Explaining a miss** (t6-e2; 100,000 entries, 384 dimensions): 11.0 to 11.7 ms without, 23.5 to 24.0 ms with. The team's own benchmark showed no cost because its probe was a hit. The fix is in `evidence/final-check/t6-e2-measure-fix.patch`.

## 4. Top three ideas

1. **t2-e2, keep PostgreSQL vectors in the row. Build this first.** One line of table setup, no API change, and the only idea with a measured gain. Existing tables need the line run by hand, and old rows move only when they are rewritten.
2. **t6-e1, name the request field that splits the chat cache.** The highest-scored idea.
3. **t6-e2, say why a lookup missed**, for a sample of misses, on the dashboard from PR 44.

This is not the judges' order: they put t6-e1 (7.75), t6-e2 (7.00) and t6-e3 (6.75) ahead of t2-e2 (6.38), before anything was measured.

## 5. Decisions for the owner

- **Removing a chat answer (t1-e1).** Exposing the scope works (I tried it), but `ChatCacheOutcome.cs` says "There is deliberately no tenant, scope, fingerprint or vector member". The other way is an opaque removal handle; that has not been tried.
- **White space in exact matches (t1-e2)** changes ADR 0006.
- **Lock-free exact lookups (t2-e1)** change the frozen engine (ADR 0007). It also calls `IEvictionPolicy.OnAccessed` outside the lock, which breaks a documented rule.

## 6. Rejected or cut

- **t1-e3**, paid answer lost when the caller cancels: documented and tested behaviour.
- **t5-e3**: merged into t1-e1.
- **`CacheEntry.GetHandle()` from t4-e2**: not needed, `WeakReference` does the same with today's API (`evidence/final-check/WeakFifo.cs`).

## 7. The judges' reasoning

Marks are in this order: evidence, user value, fit with the goal, value for effort.

- **t3-e3** J1 [10, 6, 8, 9]: Trivial fix for the very first thing a new user does.
  J2 [10, 7, 9, 10]: A broken quickstart is the first thing I would see, and it is a docs-only fix.
- **t3-e1** J1 [9, 8, 8, 9]: The docs ask users to read matched pairs, and 17 lines make that possible.
  J2 [9, 8, 8, 9]: I cannot approve Serve without reading what would have matched, and the fix is 17 lines.
- **t1-e1** J1 [9, 8, 8, 9]: Serve mode without a take-back is a blocker, and the fix is two additive properties.
  J2 [9, 8, 8, 8]: No way to retract a wrong or personal answer is a blocker for production Serve.
- **t3-e2** J1 [9, 7, 8, 8]: Hits the adopt-in-minutes goal directly and costs very little.
  J2 [9, 7, 9, 9]: The first run with OpenAI throws; that is where an impatient evaluator leaves.
- **t4-e1** J1 [9, 7, 8, 10]: Test-only, small, and protects every future store from serving purged or wrong answers.
  J2 [9, 5, 7, 8]: If I wrote a Redis store I would rely on this kit, and four tests are cheap.
- **t6-e1** J1 [8, 7, 7, 7]: Cheap diagnosis of the most likely reason an adopter sees no hits.
  J2 [8, 8, 8, 9]: A timestamp in the system prompt is the classic reason a team decides the cache does not work.
- **t5-e1** J1 [9, 6, 7, 6]: Matters for SK apps, but a trusted adapter must track SK's settings over time.
  J2 [9, 7, 8, 7]: Many .NET AI apps are on Semantic Kernel; a cache that never hits there and says nothing gets removed.
- **t6-e2** J1 [8, 7, 6, 5]: Valuable insight, but the current mechanism costs speed and needs an engine change to be safe.
  J2 [9, 7, 8, 6]: Seeing near misses on my own traffic is useful, at the price of a second search and an engine decision.
- **t1-e2** J1 [9, 6, 6, 7]: A real silent wrong hit in a narrow but plausible kind of traffic, cheap to fix.
  J2 [8, 5, 6, 7]: A wrong answer is the worst cache failure, but it needs layout-sensitive prompts, and a semantic match would often do the same for short ones.
- **t6-e3** J1 [7, 6, 6, 5]: Useful for tuning, but a new package with privacy and fidelity upkeep.
  J2 [8, 8, 8, 6]: Choosing a threshold on my own traffic and model is the thing that would let me sign off, though it is a new package to maintain.
- **t2-e2** J1 [6, 5, 6, 6]: One line of DDL, likely good at 384 dims, but measure 1536 with a warm default server before shipping.
  J2 [7, 6, 7, 8]: Cheap, safe-looking speed win for PostgreSQL users; needs a timing before anyone advertises it.
- **t2-e1** J1 [8, 5, 7, 5]: Real tail-latency behaviour, but the size is unmeasured and the fix costs memory and concurrency subtlety.
  J2 [8, 4, 7, 6]: Real stall and a small patch, but the delay is one scan in front of an LLM call and only hurts very large scopes.
- **t4-e2** J1 [8, 5, 6, 7]: A real leak in copy-paste docs; fix it with weak references and no new API.
  J2 [9, 3, 6, 6]: Fix the sample now; few teams will write an eviction policy, so the new public handle is harder to justify.
- **t4-e3** J1 [8, 4, 7, 6]: Useful for the few index authors, at some upkeep while the seam is experimental.
  J2 [8, 3, 6, 6]: Sound work for the very few people who will write an IVectorIndex.
- **t5-e2** J1 [6, 7, 7, 4]: Widens reach a lot, but it is really L-sized and a permanent compatibility surface.
  J2 [7, 5, 5, 4]: Good reach for polyglot shops, but my .NET team uses the middleware and competing gateways are mature.
- **t1-e3** J1 [7, 4, 4, 5]: True behaviour and a fair inconsistency, but a policy choice in a tiny window.
  J2 [7, 3, 4, 4]: True behaviour, narrow window, and cancel-means-cancel is what most .NET callers expect.

## 8. Looked at and dropped by the teams

**Team 1, Correctness and safety**
- ConcurrentProbe reads the scope version after the provider starts: the window is tiny next to the unavoidable retrieval-to-call gap.
- GetStreamingResponseAsync prepares at call time although the docs say first MoveNextAsync: needs a caller that mutates messages before enumerating.
- New ChatOptions properties such as Reasoning are not in the known list: they bypass the cache, which is safe.
- Endpoint query string is left out of the fingerprint: deliberate, to keep secrets out; no realistic wrong hit found.
- Scoped scope resolver taken from a fresh DI scope: already documented and fixed in preview.3.
- PostgreSQL version check and invalidation locking: read the SQL, found no lost invalidation or deadlock under the default isolation level; not stress-tested.
- In-memory partition versions, eviction and expiry races: read the code, found no defect; no stress test run.
- Two-step index exactness: read the pruning bounds, found no counterexample; not fuzzed.
- Facade GetOrCreateAsync throws when lookup or embedding fails: only write failures are promised to be swallowed, and a circuit breaker is already issue 31.
- Rejected-too-large replacement leaves the old answer in place: documented as cache unchanged.

**Team 2, Speed and memory**
- MaxBytes under-counting memory: retained bytes were only 1.05-1.14x the estimate at 1,536 dimensions and up to 1.38x at 384 with one entry per scope; a first 2-3x reading was test-program garbage.
- PostgreSQL CompactAsync delete plan: it touched 3 buffers with nothing expired and used the primary key with 30% expired on 200k rows; no problem found.
- PostgreSQL versions-row lock serialising writes per scope (FOR SHARE instead of an upsert): the docs already state writes queue on that row, and I built no evidence of the gain.
- PostgreSQL store formats its SQL string on every call: a small allocation next to a database round trip.
- RemoveByTag scanning the whole scope: already issue 28.
- In-memory flat scan over scattered vector arrays: belongs to the planned engine redesign and the existing two-step index.
- A new CacheScope instance retained per chat entry (ChatProbeRunner calls Bind per request): a few hundred bytes next to a vector of several kB.

**Team 3, First hour as a new user**
- No TTL or size limit by default, so Observe mode grows memory with traffic: documented as 'all unlimited'; a design choice, not measured.
- Unset temperature bypasses every request with no warning in preview.2: known owner decision, and main already logs a remedy (event 2017).
- Misspelled settings keys (TimeToLiv, Limit, Chat:Mod) are silently ignored: normal .NET configuration behaviour.
- GetOrCreateAsync throws when the store or embedder fails before the factory, unlike the chat middleware: documented in the XML docs.
- README settings example has Defaults limits that stop a PostgreSQL cache starting: the error is clear and "MaxEntries": null unsets it.
- PostgreSQL store on preview.2 (create, restart, hit, on my own container, now removed): worked first time.
- README settings JSON combined with the README DI code fails on the keyed generator: clear error.
- Chat client without metadata is bypassed: clear warning already.
- Serve mode with a fake chat client: worked (1 provider call for 3 requests).
- NuGet lagging main (preview.3 not published): already known.
- HTML design pages were not made by team 3; each entry folder has a README.md, and the journal is at hackathon/journal.md in the team-3 worktree.

**Team 4, Extension points**
- IMatchGuard cannot see the query text or promote the second-best: already documented as a limit.
- Embedder batching and embedding cache: already documented limits.
- A second UseMatchGuard call silently replaces the first: plausible trap, but consistent with the other Use... setters; not built into a repro.
- A SQLite or file-backed store as a new provider: already on the roadmap, and persistence is on the tracker.
- Decorating the store for persistence or metrics: ISemdisStoreDecorator is being built in PR 44.
- Conformance kit usable only from xUnit: already on the tracker.
- A broken upsert that keeps the old vector: low real-world impact, left out of e1.
- Note for the reader: each folder also has design.html (diagram with step animation, using copies of the site kit in hackathon/assets); the pages were generated but not checked in a browser. All three run.sh were rerun after deleting all bin and obj folders; the PostgreSQL container I started was removed.

**Team 5, Integrations and reach**
- Microsoft Agent Framework bypasses by default: it is the documented unset-temperature rule; with Temperature=0 it hits.
- Agent threads and multi-turn history bypass: already documented (ADR 0008).
- Aspire integration: PgVectorStoreFactory already takes a DI NpgsqlDataSource, so only a thin convenience wrapper would be new (not run under Aspire).
- HybridCache adapter: exact-key API does not fit scoped semantic lookup; no user request found.
- Plain standalone server or Docker image: already planned.
- A custom IChatClient without provider metadata bypasses as provider_unknown: documented, and it logs a warning.
- Embedding cache or batching: already a documented limit.
- Microsoft.Extensions.VectorData adapter: already on the owner's tracker.

**Team 6, Trust and insight**
- Token or money savings for served hits: the roadmap already plans token-savings metrics, and I found no new angle strong enough.
- Filing the missing cached question in ChatCacheOutcome as a defect: a custom store decorator can recover it, so it is evidence for the replay idea and not a bug.
- Full similarity histogram plus a new dashboard chart for the what-if: band tags on a counter work with the existing breakdown panel and are a six-line change.
- Showing question text or near-miss examples on the dashboard: it would break ADR 0017, so replay stays offline and separate.
- Explaining hits (which stored question matched) on the dashboard: needs question text, same ADR 0017 reason.
- Wrong-share numbers from the replay demo as a model result: QQP labels are noisy and unlabelled pairs count as wrong, so they are not claimed.

## 9. Running a repro again

Copy one team folder from `evidence/` into a clean worktree as `hackathon/`, then run its `run.sh`. Teams 1 to 5 used `a2ba609`, team 6 used `563af55`:

    git worktree add --detach /tmp/semdis-check a2ba609
    cp -R notes/hackathon/evidence/team-1 /tmp/semdis-check/hackathon
    bash /tmp/semdis-check/hackathon/e1/run.sh

`results.json` holds everything the teams and judges returned. `python3 build.py` rebuilds this file and the scoreboard.
