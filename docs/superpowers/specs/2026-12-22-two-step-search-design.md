# Two-step vector search

**What this is:** the design for a faster semantic lookup in the in-memory store. It covers the method, the measurements behind it, the memory it costs, and what must be true before it ships. Read it before you build or review the index.

> **PLANNED - not built yet:** no code for this exists in the repository. The timings come from throwaway test code on one ARM laptop. Status: draft, waiting for the owner's approval.

## Why

A semantic lookup compares the question with every stored vector in its scope. That is exact and simple, but the time grows with the scope. On an Apple M1 Pro, one lookup over 100,000 vectors of 384 dimensions takes 7.4 ms. An earlier run on the same machine with made-up vectors took 41 ms at the median for 100,000 x 1,536, and 50 ms at the 99th percentile. The chat middleware gives a semantic lookup 50 ms by default (`SemdisChatTimeouts.SemanticLookup`) and throws away a later answer, so large scopes can do all that work for nothing.

A long lookup also makes writers wait, because it holds the scope's read lock, and other readers then queue behind the writer.

## Goals

1. The same answer as today's scan, always: same entry, same score.
2. Much faster on real embeddings, on both ARM and x64.
3. All of its memory is bounded and counted towards `MaxBytes`.
4. Opt-in, and possible to switch off per server without a code change.
5. No change to `InMemoryStore.cs`. It is frozen ([ADR 0007](../../decisions/0007-core-engine-frozen-until-redesign.md)) and another change is in progress there.

## Non-goals

- Scopes far beyond one million entries. That is where an approximate index starts to make sense, and `IVectorIndexFactory` already leaves room for one.
- Stopping a lookup halfway when its deadline passes, and any change to locking. Both need the frozen file.
- Better matching. This changes how fast the best match is found, not which match is best.

## The idea

A normal vector search asks for the nearest few. A cache asks something easier: **does anything score at or above the threshold?** Thresholds are high, usually 0.8 to 0.95, so nearly every vector can be ruled out from a small part of it.

Each stored vector gets a compressed copy, one signed byte per dimension instead of four, split in two parts: the **slice** (the first third) and the **rest**.

```text
for each stored vector:
  1. slice  compare the compressed slice, add the most the rest could contribute
            below the limit? -> skip                       (most vectors stop here)
  2. rest   compare the compressed rest, for a much tighter maximum
            below the limit? -> skip                       (nearly all others stop here)
  3. exact  the same full comparison as today
            expired? -> skip.  better than the best so far? -> keep it, raise the limit
```

The limit starts at the threshold and rises to the best score found, so the work shrinks as the lookup goes on.

### Why the answer cannot change

Steps 1 and 2 never estimate. They compute a **maximum** the true score cannot exceed. For a query `q` and a stored unit vector `v`, each split into slice `s` and rest `r`, with `q'` and `v'` the compressed versions:

```text
error(v_s) = |v_s - v'_s|       stored with each vector     error(q_s) = |q_s - q'_s|      once per lookup

slice_max = q'_s . v'_s  +  (|q_s| + error(q_s)) * error(v_s)  +  error(q_s)
rest_max  = q'_r . v'_r  +  (|q_r| + error(q_r)) * error(v_r)  +  error(q_r)

step 1:  score <= slice_max + |q_r| * |v_r|
step 2:  score <= slice_max + rest_max
```

Both follow from the Cauchy-Schwarz inequality and from `v` having length 1. Four details must be right:

- **Rounding.** Add a small margin to each maximum, and start the limit slightly below the threshold. Today's scorer treats a score within `1e-5` of 1 as exactly 1, so the margin must be larger than that. The test code used `1e-5` per maximum and `2e-5` on the limit.
- **Query length.** The index receives a query that is not unit length, plus its norm. Multiply the threshold and margins by that norm. The `error(q_*)` terms already scale with the query.
- **Order.** Visit slots in order, and replace the best only when the new score is strictly higher. That picks the same entry as today when scores tie.
- **Expiry.** Check it in step 3, before raising the limit. An expired entry must never hide a live one.

## Approaches

| Approach | Speed against today | Extra vector memory | Trade-off |
|---|---|---|---|
| **Two-step** | 7x to 21x | 25 to 26% | **Recommended, and the direction the owner agreed to.** Good in every case measured |
| Compress everything, then check the best 16 | 6x to 9x | 25% | The earlier prototype. It gave the same answers in tests, but nothing guarantees it: 16 expired or near-identical entries can push out the right one |
| Slice only, no compressed rest | 1.5x to 19x | 9% | Little memory, but slow when the slice is too small for the model. Possible later as a low-memory option |
| Approximate graph (HNSW) | Not measured | More | Can miss matches, and removing entries is hard. Only worth it for very large scopes |
| Scan on several threads | 2x to 5x | None | Takes processor cores from other requests. One thread on compressed vectors already beat eight threads on full ones: 1.1 ms against 2.0 ms at 100,000 x 384, made-up vectors |

## Measurements

Apple M1 Pro, .NET 10.0.16, one thread, 200 real questions per row, slice of one third. Median, with the 99th percentile in brackets, in microseconds.

| Vectors | Threshold | Today | Best-16 prototype | Two-step | Speedup |
|---|---:|---:|---:|---:|---:|
| all-MiniLM-L6-v2, 100,000 x 384, chat prompts | 0.80 | 7,437 (12,307) | 1,116 (1,237) | 636 (1,870) | 11.7x |
| | 0.90 | 7,439 (12,441) | 1,118 (1,224) | 548 (954) | 13.6x |
| | 0.95 | 7,417 (12,310) | 1,116 (1,221) | 540 (666) | 13.7x |
| bge-small-en-v1.5, 29,000 x 384, Quora questions | 0.80 | 2,144 (3,606) | 334 (406) | 274 (802) | 7.8x |
| | 0.90 | 2,163 (3,650) | 334 (402) | 156 (211) | 13.9x |
| | 0.95 | 2,144 (3,590) | 335 (399) | 153 (174) | 14.0x |
| gte-modernbert-base, 29,000 x 768, Quora questions | 0.80 | 5,187 (6,753) | 611 (685) | 724 (870) | 7.2x |
| | 0.90 | 5,190 (6,810) | 612 (697) | 282 (464) | 18.4x |
| | 0.95 | 5,187 (6,853) | 610 (675) | 252 (297) | 20.6x |

In all 1,800 lookups the answer was the same as today's, or another entry with the same score to within one millionth.

**Weak spots.** With gte at 0.80, nearly half the vectors need step 2, and two-step is 18% slower than the prototype. At 0.80 its slowest lookups are also slower than the prototype's with all three models. It still beats today's scan in every row, at both the median and the 99th percentile.

**Not measured yet:**

- any x64 processor. The test code used an ARM-only instruction, so x64 needs its own version
- real vectors of 1,536 or 3,072 dimensions
- very low thresholds, where the first step rules out little
- adding, replacing, removing and expiring entries, and several threads at once
- the storage layout and bounds-checked code described below

## Design

### Parts

All new code sits in `src/Semdis.InMemory/Indexing/`, next to the flat index, which stays as it is.

| Part | Job |
|---|---|
| `TwoStepVectorIndex` | Implements `IVectorIndex`. Holds the original vectors by reference, as today, plus the compressed copies |
| `TwoStepVectorIndexFactory` | Implements `IVectorIndexFactory`, from the options |
| The byte comparison | One small, separately tested piece that picks the best instruction for the processor |
| `TwoStepIndexOptions` | The settings below |
| `UseTwoStepIndex()` | An extension method on `ISemdisCacheBuilder` in the `Semdis` package. Reads the options through the existing `ConfigureComponent` |

### Storage

- Per vector: one byte per dimension, plus five floats (scale and error for each part, and the length of the rest). That is 404 bytes at 384 dimensions and 1,556 at 1,536.
- Slices sit together in memory, and so do the rests, because step 1 reads only slices.
- **Fixed-size blocks, not one growing array.** Doubling one large array copies everything while the scope's write lock is held, and briefly needs both copies. Start with 1,024 vectors per block, and let the first block grow from small so a tiny scope stays tiny.
- Free blocks that become empty when entries are removed, but keep one spare so a scope at a block boundary does not allocate over and over.
- **Small scopes stay on the flat scan** and keep no compressed copies, because there is nothing to gain. When a scope reaches the minimum size, compress all its vectors in that one write. Go back only below half the minimum, so a scope near the limit does not switch back and forth.
- Removing a slot moves the last vector into it, in every array, as the contract requires.

### Slice size

One third of the dimensions, rounded to a multiple of 64: 128 for 384, 256 for 768, 512 for 1,536. This was the best single rule across the three models. Vectors under 192 dimensions stay on the flat scan.

### Processor support

| Processor | Instructions |
|---|---|
| ARM with dot product | `Dp.DotProduct`, as measured |
| x64 with AVX-VNNI | `AvxVnni` |
| x64 with AVX-512 | `Avx512BW.MultiplyAddAdjacent` |
| x64 with AVX2 | `Avx2.MultiplyAddAdjacent` |
| anything else | the flat scan, because a plain loop over bytes could be slower than today |

Two notes for x64. These instructions multiply an unsigned byte by a signed one, so take the absolute value of one side and move its sign to the other. And compressed values stay within -127 to 127, never -128, so the sum of a pair (at most 32,258) always fits in 16 bits. The processor is detected automatically, so there is no setting for it.

### Counting memory

`MaxBytes` must include the compressed copies, or a cache could use a quarter more vector memory than allowed.

- `IVectorIndexFactory` gets a member with a default body, `long EstimateBytesPerVector(int dimensions) => 0`, so existing implementations keep working.
- `InMemoryStoreFactory`, which is outside the frozen engine, adds that amount to the size estimator's result, including for a custom estimator.
- Code that builds an `InMemoryStore` by hand must pass an estimator that counts it. The docs must say so.
- The amount counts from the first entry, even while a small scope is on the flat scan. That overcounts slightly, and never undercounts.

Separately, today's estimate is 2 to 8% below the real heap size (measured at 384 and 1,536 dimensions). That gap exists without this change and is not fixed here.

### Settings

Under `Semdis:Caches:{name}:Components:TwoStepIndex`, or in code. Read once at startup.

| Setting | Default | Use |
|---|---|---|
| `Enabled` | `true` | Set to `false` on one server to return to the flat scan without a code change |
| `MinEntries` | 256, to be set by benchmark | Scope size at which compressed copies start |
| `SliceDimensions` | automatic | For a model where one third is a poor fit |

Settings that may follow, each only when somebody needs it: a low-memory mode (slice only), and a memory cap as a share of the container's limit.

## Memory safety

| Requirement | How it is checked |
|---|---|
| No `unsafe` blocks, and `AllowUnsafeBlocks` stays off | Project settings |
| Bounds-checked code by default. `Unsafe` or `LoadUnsafe` only inside the byte comparison, only if a benchmark shows more than 10% to gain, and only after checking lengths | Review, and tests at every length and block edge |
| A lookup allocates nothing | Allocation test |
| Lookups share no changing state, so many can run at once | Stress test with readers and a writer |
| Removed vectors are released at once, and clearing a scope frees its blocks | Weak-reference and heap tests |
| Counted memory is at least what the compressed copies use, apart from one partly filled block and one spare per scope | Heap test at several sizes |

## Tests

- **Same answer as the flat index** is the main one. Run random adds, replacements, removals, clears and expiries on both, and compare slot and score exactly after each step. Cover several dimensions, thresholds from 0.01 to 1, queries that are not unit length, tied scores, near-identical vectors, and scopes crossing the minimum size in both directions.
- **The maximum is never too low**: random and extreme vectors, including all-equal values, one large value, and a slice of zeros.
- **Every instruction version gives the same number** as a plain loop, including all values at plus and minus 127.
- **The existing store tests and conformance kit** run with this index too.

## Order of work

1. **x64 benchmark first.** Build the byte comparison for x64 and the scan, and time them on a real x64 machine, with real embeddings. Emulation on a Mac is not valid for timing. **Go on only if two-step is at least 3x faster than today's scan at the median in every row of the table above, and never slower at the 99th percentile.** Otherwise change the design.
2. Build the index, options, memory counting and tests.
3. Add flat against two-step to `benchmarks/Semdis.Benchmarks`, and record the results in [the benchmarks page](../../engineering/benchmarks.md).
4. Release it as opt-in. Making it the default is a separate, later decision.

Before merging: `eng/lint.sh` and CI pass on Linux, Windows and macOS, the public API files, changelog, configuration page and [index guide](../../extending/indexes-and-algorithms.md) are updated, and a decision record explains the choice.

## Left to the builder

- Exact block size and minimum scope size, set by benchmark.
- Whether to skip step 1 for the rest of a lookup when most vectors are passing it. Try this only if the slow cases matter on x64.
- Names and file layout, within the repository's rules.

## Related

- [Indexes and algorithms](../../extending/indexes-and-algorithms.md)
- [Benchmarks](../../engineering/benchmarks.md)
- [Cache engine](../../components/cache-engine/README.md)
- [The engine freeze](../../decisions/0007-core-engine-frozen-until-redesign.md)
