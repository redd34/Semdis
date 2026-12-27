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
```

The command prints PASS when every row is at least 3x faster at the median, no slower at the 99th percentile, and has no different answer.

> **Not measured on x64.** These numbers are from an ARM processor. Run the command on your server before you rely on them there.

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
| 29,000 real, all-MiniLM-L6-v2 | 0.80 | 1,683 us (2,057) | 126 us (149) | 206 us (309) |
| | 0.90 | 1,684 us (2,321) | 126 us (142) | 204 us (298) |
| | 0.95 | 1,686 us (2,009) | 122 us (135) | 202 us (286) |
| 29,000 real, bge-small-en-v1.5 | 0.80 | 1,749 us (3,459) | 362 us (859) | 257 us (428) |
| | 0.90 | 1,732 us (3,488) | 182 us (348) | 269 us (443) |
| | 0.95 | 1,756 us (3,090) | 180 us (376) | 266 us (435) |
| 100,000 **made up** | 0.80 | 5,734 us (8,009) | 809 us (914) | 227 us (381) |
| | 0.90 | 5,734 us (7,987) | 813 us (825) | 230 us (375) |
| | 0.95 | 5,735 us (8,014) | 812 us (910) | 224 us (368) |

The made-up vectors are 500 topics, with groups of three similar questions around each topic. Real questions are less regular, so take these rows as a guide to the time, not to how many matches are missed.

**Writes**, in an index of that size, median with the 99th percentile in brackets:

| Vectors | Two-step, insert | Two-step, removal | HNSW, insert | HNSW, removal |
|---|---:|---:|---:|---:|
| 29,000 real, all-MiniLM-L6-v2 | 0.8 us (0.9) | 0.1 us (0.3) | 358 us (675) | 124 us (313) |
| 29,000 real, bge-small-en-v1.5 | 0.8 us (1.8) | 0.3 us (4.2) | 453 us (943) | 132 us (406) |
| 100,000 made up | 0.7 us (0.8) | under 0.1 us (0.2) | 528 us (1,048) | 282 us (429) |

**Missed matches.** In every row above all three indexes gave the same answers for all 200 queries. Without a threshold, the HNSW index found the nearest entry for 198 of 200 queries on real data, for both models. A larger run with 25,400 stored and 2,000 other questions (all-MiniLM-L6-v2) shows what `SearchCandidates` does. 919 of the queries have a match at 0.80 or higher:

| `SearchCandidates` | Median lookup | Matches missed at 0.80 | Nearest entry not found, without a threshold | The same two, after 60,000 random entries were removed and added again |
|---:|---:|---:|---:|---:|
| 16 | 103 us | 2 of 919 | 79 of 2,000 | 1 and 73 |
| 32 | 163 us | 0 | 33 | 1 and 32 |
| 64 (default) | 268 us | 0 | 12 | 0 and 9 |

This command runs the comparison of the first two tables on real questions, and counts the different answers:

```sh
dotnet run -c Release --project eval/Semdis.Eval -- --search 29200
```

The bge-small rows are its output. The all-MiniLM-L6-v2 and the made-up rows come from the same comparison code, started by a small program that is not in the repository, on saved vectors. The run with 2,000 queries comes from another such program.

Each comparison was run two or three times, and the tables show the last run, when the machine was least busy. The other runs had medians up to about 50% higher, once three times higher, and some far higher 99th percentiles. No run had a different answer at any of the thresholds.

> **Not measured on x64**, and not with 100,000 real questions.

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
