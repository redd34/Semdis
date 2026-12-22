# Semdis hackathon report, 22 December 2026

Open `site/index.html` for the scoreboard and the design pages. This file is the full record.

**Result:** 6 teams, 17 entries, 2 blind judges. 16 distinct entries (two teams found the same defect), 15 accepted, 1 rejected: 9 confirmed defects and 6 working ideas. All repros were run by the team, by both judges, and once more by me.

## 1. Ranked table

Scores are the average of evidence, user value, fit with the goal and value for effort, each out of 10.

| # | Entry | Title | Type | Size | Judge 1 | Judge 2 | Average | Final call |
|---|---|---|---|---|---|---|---|---|
<!--TABLE-->

**Where the judges disagreed**
- **t1-e1 and t5-e3** are the same defect. Judge 1 kept t1-e1 as the tighter one; judge 2 kept t5-e3 because it also covers per-request tags. It is counted once, with the score each judge gave the copy they kept.
- **t6-e3** (1.5 apart): judge 2 wants to tune on real traffic; judge 1 sees a new package that stores real questions.
- **t4-e1** and **t2-e2** (1.25 apart each): judge 1 values the kit tests more, because every future store depends on them. On PostgreSQL storage judge 1 feared a slowdown at 1,536 dimensions; my measurement did not show one.
- **t6-e1** and **t6-e2** (1.0 apart): judge 2 scored both higher.

## 2. Final checks, entry by entry

<!--CHECKS-->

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

<!--LINES-->

## 8. Looked at and dropped by the teams
<!--DROPPED-->

## 9. Running a repro again

Copy one team folder from `evidence/` into a clean worktree as `hackathon/`, then run its `run.sh`. Teams 1 to 5 used `a2ba609`, team 6 used `563af55`:

    git worktree add --detach /tmp/semdis-check a2ba609
    cp -R notes/hackathon/evidence/team-1 /tmp/semdis-check/hackathon
    bash /tmp/semdis-check/hackathon/e1/run.sh

`results.json` holds everything the teams and judges returned. `python3 build.py` rebuilds this file and the scoreboard.
