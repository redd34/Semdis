# Benchmarks

**What this is:** what the benchmark project measures, how to run it again, and one set of results with the hardware they came from. Read it before you quote a Semdis speed number, or when you change something that could slow lookups down.

The project is `benchmarks/Semdis.Benchmarks` (BenchmarkDotNet). The solution build compiles it, but CI never runs it.

## What is measured

Except for the metrics benchmark, all runs use a store with **10,000 entries and 1536-dimension vectors** (the size of a common embedding model). The data is made up from a fixed random seed, so every run uses the same data. No network and no embedding calls are involved: it calls `InMemoryStore` directly, so the numbers are the engine only, except in [metrics overhead](#metrics-overhead).

| Benchmark class | Cases | Question it answers |
|---|---|---|
| `ExactMatchBenchmarks` | exact hit, exact miss | How fast is a lookup by question text? |
| `SemanticLookupBenchmarks` | semantic hit (cosine 0.95), semantic miss, each with the flat scan and with the [two-step index](../extending/indexes-and-algorithms.md#the-two-step-index) | How fast is a lookup by vector among 10,000 entries? |
| `NormalizationOverheadBenchmarks` | normalized vs ordinal matching: clean text, text that needs normalizing, miss | What does normalized exact matching cost compared with ordinal? ([ADR 0006](../decisions/0006-normalized-exact-matching-no-added-latency.md) says it adds no latency; this checks it.) |
| `MetricsOverheadBenchmarks` | exact hit with metrics off, on with nothing listening, on with the dashboard listening | What does `AddMetrics()` cost? One entry in the store, because the work around the lookup is what counts. |

## Run it again

```sh
dotnet run -c Release --project benchmarks/Semdis.Benchmarks -- --filter '*'
```

Use a quiet machine, plugged in, with nothing else running. The default job is BenchmarkDotNet's `ShortRun` (3 warmup and 3 measured iterations), which is fast but noisy. For steadier numbers add `--job default`. Results land in `BenchmarkDotNet.Artifacts/`.

## Results

Run on the engine as of commit `b0dea3a` (`main` at the time, before the release-readiness changes, which do not touch the engine). Short job. Copied here by hand.

| Item | Value |
|---|---|
| CPU | Apple M4 Max, 16 cores (1 CPU) |
| Memory | 64 GB |
| OS | macOS 26.5.1 (Darwin 25.5.0), arm64 |
| .NET | SDK 10.0.103, runtime 10.0.3, Arm64 RyuJIT |
| BenchmarkDotNet | 0.15.8 |

### Exact match and semantic lookups (10,000 entries x 1536 dimensions, flat scan)

| Case | Mean | Median | P95 | Allocated |
|---|---:|---:|---:|---:|
| Exact hit | 51.11 ns | 51.17 ns | 51.20 ns | none |
| Exact miss | 40.52 ns | 40.53 ns | 40.78 ns | none |
| Semantic hit | 1.721 ms | 1.719 ms | 1.727 ms | none |
| Semantic miss | 1.726 ms | 1.722 ms | 1.737 ms | none |

### Flat scan against two-step index

Run on 22 December 2026 on the same machine, .NET 10.0.3, one thread.

**Real embeddings**, 29,000 stored Quora questions x 384 dimensions, 200 other questions as queries. Per lookup, median with the 99th percentile in brackets. Both indexes gave the same entry and score for every query.

| Model | Threshold | Flat scan | Two-step | Speed-up |
|---|---:|---:|---:|---:|
| all-MiniLM-L6-v2 | 0.80 | 1,067 us (1,991) | 97 us (637) | 11.0x |
| | 0.90 | 1,066 us (2,019) | 87 us (112) | 12.2x |
| | 0.95 | 1,060 us (1,983) | 87 us (99) | 12.2x |
| bge-small-en-v1.5 | 0.80 | 953 us (1,628) | 163 us (246) | 5.8x |
| | 0.90 | 950 us (1,642) | 84 us (95) | 11.3x |
| | 0.95 | 945 us (1,636) | 84 us (99) | 11.3x |

```sh
dotnet run -c Release --project eval/Semdis.Eval -- --search 29200                      # all-MiniLM-L6-v2
dotnet run -c Release --project eval/Semdis.Eval -- --search 29200 --model bge-small
dotnet run -c Release --project eval/Semdis.Eval -- --search 29200 --model gte-modernbert-base
dotnet run -c Release --project eval/Semdis.Eval -- --search 100000 --split train       # all-MiniLM-L6-v2
```

The command prints PASS when every row is at least 3x faster at the median, no slower at the 99th percentile, and has no different answer.

**On x64**, the same comparison on 27 December 2026, on the machines that GitHub Actions gives to public repositories. They are virtual machines that share their processor, so read the numbers as a guide. Every run gave the same entries and scores as the flat scan. The range covers all machines and repeated runs with that processor.

| Data | Processor | Flat scan | Two-step at 0.80 | Two-step at 0.90 and 0.95 | Speed-up |
|---|---|---:|---:|---:|---:|
| all-MiniLM-L6-v2, 29,000 x 384 | Intel Xeon Platinum 8573C | 1,468 to 1,770 us | 199 to 267 us | 188 to 222 us | 5.7x to 8.1x |
|  | AMD EPYC 9V74 | 1,655 to 2,083 us | 174 to 179 us | 160 to 175 us | 9.4x to 12.6x |
|  | AMD EPYC 7763 | 2,541 to 3,538 us | 206 to 220 us | 195 to 208 us | 12.3x to 17.4x |
|  | AMD EPYC 9V45 | 1,784 to 1,884 us | 89 to 97 us | 88 to 95 us | 19.0x to 20.7x |
| bge-small-en-v1.5, 29,000 x 384 | Intel Xeon Platinum 8573C | 1,480 to 1,695 us | 409 to 432 us | 196 to 226 us | 3.7x to 7.6x |
|  | AMD EPYC 9V74 | 1,455 to 1,512 us | 326 us | 160 to 163 us | 4.5x to 9.3x |
|  | AMD EPYC 7763 | 2,403 to 2,701 us | 427 to 465 us | 199 to 205 us | 5.5x to 13.4x |
| gte-modernbert-base, 29,000 x 768 | Intel Xeon Platinum 8573C | 2,652 to 4,411 us | 777 to 1,030 us | 296 to 413 us | 3.4x to 11.9x |
|  | AMD EPYC 7763 | 4,947 to 5,580 us | 901 to 1,264 us | 291 to 323 us | 4.3x to 18.8x |
|  | AMD EPYC 9V45 | 2,884 to 2,975 us | 401 to 417 us | 132 to 155 us | 7.1x to 22.0x |
| all-MiniLM-L6-v2, 99,800 x 384 (training split) | Intel Xeon Platinum 8573C | 5,889 to 6,331 us | 684 to 747 us | 666 to 735 us | 7.9x to 9.4x |
|  | AMD EPYC 9V74 | 6,061 to 6,158 us | 1,668 to 1,699 us | 1,493 to 1,739 us | 3.5x to 4.1x |
|  | AMD EPYC 9V45 | 5,694 to 6,298 us | 396 to 473 us | 371 to 415 us | 12.8x to 16.1x |

The index uses the first of AVX-VNNI, AVX-512 and AVX2 that the processor has. Each was also timed on the same machine with the better ones switched off. A cell is the middle of all medians, from runs that reported which version they used. Whether AVX-VNNI is there also depends on the virtual machine, not only on the processor. The EPYC 7763 has only AVX2.

| Processor | Data | AVX-VNNI | AVX-512 | AVX2 |
|---|---|---:|---:|---:|
| Intel Xeon Platinum 8573C | gte-modernbert-base, 29,000 x 768 | 314 us | 352 us | 397 us |
| Intel Xeon Platinum 8573C | all-MiniLM-L6-v2, 99,800 x 384 (training split) | 724 us | 738 us | 879 us |
| AMD EPYC 9V74 | all-MiniLM-L6-v2, 29,000 x 384 | not available | 161 us | 170 us |
| AMD EPYC 9V74 | all-MiniLM-L6-v2, 99,800 x 384 (training split) | not available | 1,626 us | 1,842 us |
| AMD EPYC 9V45 | all-MiniLM-L6-v2, 29,000 x 384 | 91 us | 95 us | 131 us |
| AMD EPYC 9V45 | gte-modernbert-base, 29,000 x 768 | 148 us | 145 us | 197 us |
| AMD EPYC 9V45 | all-MiniLM-L6-v2, 99,800 x 384 (training split) | 391 us | 494 us | 571 us |

Both newer versions are faster than AVX2, so all of them stay. AVX-VNNI gains between nothing and a fifth over AVX-512, and some processors have it without AVX-512.

**One case missed the bar of 3x.** With both newer versions switched off on the Xeon, gte-modernbert-base at 0.80 was 2.7x faster than the flat scan (two runs). On another, slower machine with the same processor it was 4.3x. At that threshold nearly half of its vectors need the full comparison. The same processor with its normal settings passed. So did the EPYC 7763, which really has only AVX2: 4.3x to 5.6x at 0.80, on three machines.

**Made-up vectors**, `SemanticLookupBenchmarks`, 10,000 x 1536, short job. Random vectors are nowhere near each other, so this is the best case for two steps; quote the table above instead.

| Case | Flat scan, mean | Two-step, mean | Allocated |
|---|---:|---:|---:|
| Semantic hit | 1,720 us | 88 us | none |
| Semantic miss | 1,744 us | 85 us | none |

**Small scopes**, made-up vectors, threshold 0.85, after warm-up. This is why compressed copies start at 256 entries by default: below that a flat scan takes only microseconds.

| Entries | 384 dimensions, flat / two-step | 1536 dimensions, flat / two-step |
|---:|---:|---:|
| 128 | 4.5 / 0.9 us | 22 / 2.9 us |
| 256 | 8.8 / 1.2 us | 45 / 4.0 us |
| 512 | 17 / 1.9 us | 89 / 6.4 us |

### HNSW index

Run on 28 December 2026 on an **Apple M1 Pro** (macOS 15.7, .NET 10.0.16), one thread, so do not compare these times with the M4 Max tables above. Other programs were running. The [HNSW index](../extending/indexes-and-algorithms.md#the-hnsw-index) has its default settings, except that its graph starts at 128 entries. Per lookup, median with the 99th percentile in brackets.

| Vectors, 384 dimensions | Threshold | Flat scan | Two-step | HNSW |
|---|---:|---:|---:|---:|
| 29,000 real, all-MiniLM-L6-v2 | 0.80 | 2,148 us (3,801) | 170 us (216) | 211 us (303) |
| | 0.90 | 2,148 us (3,803) | 159 us (185) | 209 us (293) |
| | 0.95 | 2,148 us (3,794) | 158 us (191) | 211 us (291) |
| 29,000 real, bge-small-en-v1.5 | 0.80 | 2,149 us (3,408) | 365 us (584) | 212 us (297) |
| | 0.90 | 2,151 us (3,417) | 159 us (173) | 209 us (282) |
| | 0.95 | 2,151 us (3,572) | 158 us (200) | 212 us (299) |
| 99,800 **made up** | 0.80 | 7,386 us (12,288) | 853 us (931) | 245 us (368) |
| | 0.90 | 7,390 us (12,310) | 858 us (880) | 256 us (422) |
| | 0.95 | 7,395 us (12,292) | 900 us (1,097) | 246 us (365) |

The made-up vectors are 500 topics, with groups of three similar questions around each topic. Real questions are less regular, so take these rows as a guide to the time, not to how many matches are missed.

**Writes**, in an index of that size, median with the 99th percentile in brackets:

| Vectors | Two-step, insert | Two-step, removal | HNSW, insert | HNSW, removal |
|---|---:|---:|---:|---:|
| 29,000 real, all-MiniLM-L6-v2 | 1.0 us (3.5) | 0.2 us (3.9) | 359 us (701) | 148 us (377) |
| 29,000 real, bge-small-en-v1.5 | 1.0 us (3.6) | 0.2 us (4.0) | 369 us (725) | 135 us (395) |
| 99,800 made up | 1.0 us (1.1) | 0.2 us (0.4) | 402 us (994) | 138 us (469) |

**Removing many entries at once.** `RemoveByTag` of half the entries of a scope, one run each. At that time (before 2026-12-28) the longest lookup on another thread took as long, because it had to wait:

| Entries | Flat scan | Two-step | HNSW |
|---|---:|---:|---:|
| 28,000 real, all-MiniLM-L6-v2 | 18 ms | 15 ms | 2,036 ms |
| 100,000 made up | 51 ms | 54 ms | 7,951 ms |

Since then a removal lets lookups run in between. The same removal of 50,000 of 100,000 made-up entries, on the same machine, one run each, with one thread that looks up all the time:

| Index | Removal, before | Removal, now | Longest lookup, before | Longest lookup, now |
|---|---:|---:|---:|---:|
| Two-step | 77 ms | 98 ms | 76 ms | 14 ms |
| HNSW | 5,721 ms | 6,757 ms | 5,722 ms | 113 ms |

**Expired entries that are still in the scope.** 28,000 real questions (all-MiniLM-L6-v2), 300 queries at 0.80, median with the 99th percentile in brackets. The answers were the same in every row. When nearly everything has expired, the HNSW index gives up on its graph and scans:

| Expired | Flat scan | HNSW |
|---:|---:|---:|
| none | 2,086 us (3,449) | 185 us (270) |
| 50% | 2,070 us (3,315) | 320 us (475) |
| 90% | 2,079 us (3,340) | 1,224 us (2,051) |
| 95% | 2,081 us (3,444) | 2,331 us (3,614) |
| 99% | 2,107 us (3,338) | 3,091 us (4,405) |
| all | 2,071 us (3,321) | 3,011 us (4,306) |

**Missed matches.** In the first table all three indexes gave the same answers for all 200 queries in every row. Without a threshold, the HNSW index found the nearest entry for 198 of 200 queries on real data, for both models. A larger run with 25,400 stored and 2,000 other questions (all-MiniLM-L6-v2) shows what `SearchCandidates` does. 919 of the queries have a match at 0.80 or higher:

| `SearchCandidates` | Median lookup | Matches missed at 0.80 | Nearest entry not found, without a threshold | The same two, after 60,000 random entries were removed and added again |
|---:|---:|---:|---:|---:|
| 16 | 103 us | 2 of 919 | 79 of 2,000 | 1 and 73 |
| 32 | 163 us | 0 | 33 | 1 and 32 |
| 64 (default) | 268 us | 0 | 12 | 0 and 9 |

These commands print the rows for real questions of the first two tables, and count the different answers:

```sh
dotnet run -c Release --project eval/Semdis.Eval -- --search 29200                      # all-MiniLM-L6-v2
dotnet run -c Release --project eval/Semdis.Eval -- --search 29200 --model bge-small
```

The made-up rows come from the same comparison code, started by a small program that is not in the repository. The tables about removals, expired entries and `SearchCandidates` come from other such programs.

The comparison was run twice on the real questions and once on the made-up vectors. The tables show the second run. The medians of the HNSW index in the first run were within 10% of it.

**On x64, with 100,000 real questions** (all-MiniLM-L6-v2), on 28 December 2026 on the virtual machines of GitHub Actions. The range covers all thresholds and runs: four on two machines with the EPYC 7763, and two on one machine for each other row. All three indexes gave the same answers in every row, and without a threshold the HNSW index found the nearest entry for 198 of 200 queries.

| Entries | Processor | Flat scan | Two-step | HNSW | HNSW, insert | HNSW, removal |
|---|---|---:|---:|---:|---:|---:|
| 29,000 | AMD EPYC 7763 | 2,734 to 2,792 us | 194 to 205 us | 226 to 259 us | 362 to 363 us | 134 to 135 us |
| 99,800 | AMD EPYC 7763 | 9,972 to 11,637 us | 696 to 1,678 us | 273 to 370 us | 453 to 530 us | 119 to 135 us |
| 99,800 | AMD EPYC 9V74 | 5,699 to 5,763 us | 629 to 801 us | 303 to 354 us | 492 to 504 us | 114 to 117 us |

```sh
dotnet run -c Release --project eval/Semdis.Eval -- --search 100000 --split train
```

> **Not measured in larger scopes.**

### Normalization overhead (exact lookups)

| Case | Mean | P95 | Compared with ordinal clean text |
|---|---:|---:|---:|
| Ordinal, clean text | 34.78 ns | 37.19 ns | 1.00 |
| Normalized, clean text | 53.28 ns | 56.41 ns | 1.54 |
| Normalized, text that needs normalizing | 93.29 ns | 96.02 ns | 2.69 |
| Ordinal, miss | 17.91 ns | 18.00 ns | 0.52 |
| Normalized, miss | 42.23 ns | 42.80 ns | 1.22 |

### Metrics overhead

What `AddMetrics()` adds to an exact hit in the in-memory store. The calls go through the asynchronous `ISemdisStore` contract and the store holds one entry, so compare these rows with each other and not with the tables above. The goals are at most 10 ns when nothing listens, and at most 250 ns when the dashboard does. Same machine as above, on 22 December 2026, with `--filter '*MetricsOverhead*' --warmupCount 6 --iterationCount 20`.

| Case | Mean | Added by metrics | Allocated |
|---|---:|---:|---:|
| Exact hit, metrics off | 55.1 ns | - | 0 B |
| Exact hit, metrics on, nothing listening | 53.4 ns | none measurable (below the noise of about 2 ns) | 0 B |
| Exact hit, metrics on, dashboard listening | 120.4 ns | 65 ns | 0 B |

An exact hit is the hardest case, because it is the fastest call. A semantic lookup makes the same few measurements and takes far longer, so there the difference disappears. See [cache metrics](../components/telemetry/README.md#cache-metrics).

## Does p95 below 5 ms hold?

**Yes, on this machine.** The p95 of a semantic lookup over 10,000 x 1536 entries is about 1.7 ms, and an exact lookup is well under a microsecond. Both are far under 5 ms.

Read this with care:

- **P95 here is the 95th percentile of the measured iteration averages** (BenchmarkDotNet's `StatisticColumn.P95` over 3 iterations in the short job), not of every single call. It is a good guide to steadiness, not a real tail-latency figure.
- **It is one fast machine.** A smaller CPU, a busy server or a cloud VM can be several times slower. The scan cost grows in a straight line with the number of entries and the dimension, so 100,000 entries would be roughly ten times slower. Rerun it on your hardware.
- **Normalizing costs a few tens of nanoseconds** on this data: about 18 ns more for clean text and about 58 ns more when the text needs fixing. This is far below the cost of an embedding call, but it is not zero, so "adds no latency" in ADR 0006 means "no measurable effect on a request", not "free". Nothing is allocated either way.
- **The engine is changing.** These numbers describe the engine as it is now ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)) and are not a guarantee.

## Related

- [Engineering overview](README.md)
- [Cache engine](../components/cache-engine/README.md)
- [Telemetry](../components/telemetry/README.md)
- [Roadmap](../roadmap.md)
