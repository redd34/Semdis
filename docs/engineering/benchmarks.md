# Benchmarks

**What this is:** what the benchmark project measures, how to run it again, and one set of results with the hardware they came from. Read it before you quote a Semdis speed number, or when you change something that could slow lookups down.

The project is `benchmarks/Semdis.Benchmarks` (BenchmarkDotNet). The solution build compiles it, but CI never runs it.

## What is measured

Except for the metrics benchmark, all runs use a store with **10,000 entries and 1536-dimension vectors** (the size of a common embedding model). The data is made up from a fixed random seed, so every run uses the same data. No network and no embedding calls are involved: it calls `InMemoryStore` directly, so the numbers are the engine only, except in [metrics overhead](#metrics-overhead).

| Benchmark class | Cases | Question it answers |
|---|---|---|
| `ExactMatchBenchmarks` | exact hit, exact miss | How fast is a lookup by question text? |
| `SemanticLookupBenchmarks` | semantic hit (cosine 0.95), semantic miss | How fast is a lookup by vector? This scans all 10,000 entries. |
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

**Exact match and semantic lookups (10,000 entries x 1536 dimensions)**

| Case | Mean | Median | P95 | Allocated |
|---|---:|---:|---:|---:|
| Exact hit | 51.11 ns | 51.17 ns | 51.20 ns | none |
| Exact miss | 40.52 ns | 40.53 ns | 40.78 ns | none |
| Semantic hit | 1.721 ms | 1.719 ms | 1.727 ms | none |
| Semantic miss | 1.726 ms | 1.722 ms | 1.737 ms | none |

**Normalization overhead (exact lookups)**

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
- **The engine will be redesigned.** These numbers describe the engine as it is now ([ADR 0007](../decisions/0007-core-engine-frozen-until-redesign.md)) and are not a guarantee.

## Related

- [Engineering overview](README.md)
- [Cache engine](../components/cache-engine/README.md)
- [Telemetry](../components/telemetry/README.md)
- [Roadmap](../roadmap.md)
