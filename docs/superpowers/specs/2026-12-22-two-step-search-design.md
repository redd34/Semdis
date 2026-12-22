# Two-step vector search

**What this is:** the design for a faster semantic lookup in the in-memory store. It covers the method, the measurements behind it, the memory it costs, and what must be true before it ships. Read it before you build or review the index.

> **Status: reviewed, corrected and built, as an opt-in index.** One gate is open: the speed on x64 has not been measured (see [Order of work](#order-of-work)). [What the review changed](#what-the-review-changed) lists every correction to the first draft.

## Why

A semantic lookup compares the question with every stored vector in its scope. That is exact and simple, but the time grows with the scope. On an Apple M1 Pro, one lookup over 100,000 vectors of 384 dimensions takes 7.4 ms. An earlier run on the same machine with made-up vectors took 41 ms at the median for 100,000 x 1,536, and 50 ms at the 99th percentile. The chat middleware gives a semantic lookup 50 ms by default (`SemdisChatTimeouts.SemanticLookup`) and throws away a later answer, so large scopes can do all that work for nothing.

A long lookup also makes writers wait, because it holds the scope's read lock, and other readers then queue behind the writer.

## Goals

1. The same answer as today's scan, always: the same entry with exactly the same score, even among near-ties.
2. Much faster on real embeddings, on both ARM and x64.
3. Its memory is bounded and counted towards `MaxBytes`, except for the empty end of the last block of a scope (at most about 100 KB).
4. Opt-in, and possible to switch off per server without a code change.
5. No change to existing engine logic. [ADR 0007](../../decisions/0007-core-engine-frozen-until-redesign.md) freezes it, but allows new components behind the existing interfaces, which is what this is. Another change is also in progress in `InMemoryStore.cs`.

## Non-goals

- Scopes far beyond one million entries. That is where an approximate index starts to make sense, and `IVectorIndexFactory` already leaves room for one.
- Stopping a lookup halfway when its deadline passes, and any change to locking. Both need the frozen file.
- Better matching. This changes how fast the best match is found, not which match is best.

## What the review changed

| First draft | Problem | Now |
|---|---|---|
| Error terms in the query's own units | A valid query can be as short as about 1e-19. With thousands of dimensions its squared errors all underflow to zero, and the maximum comes out too low | Everything is measured relative to the largest value of the part |
| A fixed margin of `1e-5` | Not a bound: the rounding error of a dot product grows with the number of dimensions | `(dimensions + 64) * 2^-22`, twice the worst case. Scores that are reported as exactly 1 are handled by the limit, not by the margin |
| Blocks of 1,024 vectors and a spare | Up to two of them per scope are unused and not counted, which adds up with many small tenants, and their arrays land on the large object heap | Blocks of 64 or fewer, no spare, and compressed copies never start below 128 entries |
| "Same entry, same score", measured as "or another entry within one millionth" | The measurement was weaker than the goal | Slot and score must be equal, in the tests and in the timing tool |
| Run the conformance kit with this index | The kit uses 8 dimensions, which always means the flat scan, so it would have proved nothing | An adapter in the tests spreads them over 192 dimensions. Two whole stores, flat and two-step, also get the same 3,000 random operations and must answer alike |
| One row at a time | Near the threshold, "skip or not" is a coin toss for the processor, and wrong guesses cost more than the comparison. bge at 0.80 gained only 3.4x | Step 1 handles a block of 64 rows without branching and returns a bit mask |
| Absolute value and sign for every x64 version | Needed only where the instruction wants an unsigned side | Only AVX-VNNI does it. AVX2 and AVX-512 widen to 16 bits, which is exact |
| `Enabled` switches a server off | Code runs after configuration, so `Enabled = true` in code would defeat the switch | Documented: leave `Enabled` out of the code |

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

slice_max = q'_s . v'_s  +  (|q_s| + error(q_s)) * error(v_s)  +  error(q_s) * |v_s|
rest_max  = q'_r . v'_r  +  (|q_r| + error(q_r)) * error(v_r)  +  error(q_r) * |v_r|

step 1:  score <= slice_max + |q_r| * |v_r|
step 2:  score <= slice_max + rest_max
```

Both follow from the Cauchy-Schwarz inequality. Seven details must be right:

- **Rounding.** Float rounding can push the computed score above the computed maximum, and the error grows with the number of dimensions. **A fixed margin is not safe:** with `1e-5`, constructed vectors gave a different answer in 2 of 3,000 cases at 3,072 dimensions and 8 of 3,000 at 4,096. `2 * dimensions / 2^24` gave none. The code uses twice that, `(dimensions + 64) * 2^-22`, which costs nothing measurable.
- **Starting limit.** Today's scorer reports a score within `1e-5` of 1 as exactly 1. Start the limit at the threshold, or at `1 - 1e-5` when the threshold is higher, minus the margin. A raised limit never passes 1 minus the margin. A threshold of -1 rules nothing out, because the scorer raises lower scores to -1.
- **Query length.** The index receives a query that is not unit length, plus its norm. The query's step, error and length are divided by that norm, so the limit stays in terms of the similarity.
- **Wrong lengths.** The margin assumes that both vectors have length 1. The compressed parts are measured precisely, so check it: a query whose measured length is not 1 gets the flat scan, and a stored vector whose length is not 1 is never ruled out.
- **Very small queries.** In float, the squares of a query with a norm near `1e-19` underflow to zero and real matches are lost. Measure everything relative to the largest value of the part, and add up the squares in double. The margin covers the final rounding to float. The store rejects queries shorter than that; if the index is called directly with one, it uses the full comparison.
- **Order.** Visit slots in order, and replace the best only when the new score is strictly higher. That picks the same entry as today when scores tie.
- **Expiry.** Check it in step 3, before raising the limit. An expired entry must never hide a live one.

## Approaches

| Approach | Speed against today | Extra vector memory | Trade-off |
|---|---|---|---|
| **Two-step** | 6.5x to 19x | 25 to 26% | **Recommended, and the direction the owner agreed to.** Good in every case measured |
| Compress everything, then check the best 16 | 6x to 9x | 25% | The earlier prototype. It gave the same answers in tests, but nothing guarantees it: 16 expired or near-identical entries can push out the right one |
| Slice only, no compressed rest | 1.5x to 19x | 9% | Little memory, but slow when the slice is too small for the model. Possible later as a low-memory option |
| Approximate graph (HNSW) | Not measured | More | Can miss matches, and removing entries is hard. Only worth it for very large scopes |
| Scan on several threads | 2x to 5x | None | Takes processor cores from other requests. One thread on compressed vectors already beat eight threads on full ones: 1.1 ms against 2.0 ms at 100,000 x 384, made-up vectors |

## Measurements

### The code as built

Apple M4 Max, .NET 10.0.3, one thread, 29,000 stored Quora questions x 384 dimensions, 200 other questions as queries, three rounds. Median, with the 99th percentile in brackets, in microseconds. Every answer was equal in slot and score.

| Model | Threshold | Flat scan | Two-step | Speedup |
|---|---:|---:|---:|---:|
| all-MiniLM-L6-v2 | 0.80 | 1,067 (1,991) | 97 (637) | 11.0x |
| | 0.90 | 1,066 (2,019) | 87 (112) | 12.2x |
| | 0.95 | 1,060 (1,983) | 87 (99) | 12.2x |
| bge-small-en-v1.5 | 0.80 | 953 (1,628) | 163 (246) | 5.8x |
| | 0.90 | 950 (1,642) | 84 (95) | 11.3x |
| | 0.95 | 945 (1,636) | 84 (99) | 11.3x |

Repeat it with `dotnet run -c Release --project eval/Semdis.Eval -- --search 29200` (add `--model bge-small`). It prints PASS or FAIL against the gate below.

Other findings while building it:

- **Low thresholds do not hurt.** From nearly 0 to 0.7 it is still 4.5x to 7x faster, so there is no need to skip step 1 adaptively.
- **Small scopes gain too, but not much time:** 128 vectors of 384 dimensions take 0.9 instead of 4.5 microseconds, 256 take 1.2 instead of 8.8. Hence `MinEntries` 256: below it there is little to win for the memory.
- **Bounds checks stay.** Unchecked loads gained 1 to 4%, below the 10% this document asked for.
- **Writes cost more:** about 0.6 to 2.7 microseconds per stored vector.

### The prototype

Apple M1 Pro, .NET 10.0.16, one thread, 200 real questions per row, slice of one third. Median, with the 99th percentile in brackets, in microseconds. The test code used `2 * dimensions / 2^24` as the margin, blocks of up to 256 vectors and unchecked reads. The best-16 column comes from an earlier run on the same data.

| Vectors | Threshold | Today | Best-16 prototype | Two-step | Speedup |
|---|---:|---:|---:|---:|---:|
| all-MiniLM-L6-v2, 100,000 x 384, chat prompts | 0.80 | 7,396 (12,920) | 1,116 (1,237) | 656 (1,883) | 11.3x |
| | 0.90 | 7,401 (12,925) | 1,118 (1,224) | 576 (887) | 12.8x |
| | 0.95 | 7,393 (12,871) | 1,116 (1,221) | 578 (697) | 12.8x |
| bge-small-en-v1.5, 29,000 x 384, Quora questions | 0.80 | 2,142 (3,653) | 334 (406) | 270 (766) | 7.9x |
| | 0.90 | 2,141 (3,658) | 334 (402) | 156 (176) | 13.7x |
| | 0.95 | 2,141 (3,648) | 335 (399) | 155 (168) | 13.9x |
| gte-modernbert-base, 29,000 x 768, Quora questions | 0.80 | 5,166 (7,123) | 611 (685) | 798 (909) | 6.5x |
| | 0.90 | 5,165 (7,127) | 612 (697) | 288 (409) | 17.9x |
| | 0.95 | 5,166 (7,115) | 610 (675) | 269 (290) | 19.2x |

In all 1,800 lookups the two-step scan returned exactly the same entry as today's scan.

**Weak spots.** With gte at 0.80, nearly half the vectors need step 2, and two-step is 31% slower than the prototype. At 0.80 its slowest lookups are also slower than the prototype's with all three models. It still beats today's scan in every row, at both the median and the 99th percentile.

**Not measured yet:**

- **any x64 processor.** The AVX2 version gives the right answers under emulation, which says nothing about its speed. The AVX-512 and AVX-VNNI versions have not run at all: their tests skip on processors without the instructions
- real vectors of 1,536 or 3,072 dimensions

## Design

### Parts

All new code sits in `src/Semdis.InMemory/Indexing/`, next to the flat index, which stays as it is.

| Part | Job |
|---|---|
| `TwoStepVectorIndex` | Implements `IVectorIndex`. Holds the original vectors by reference, as today, plus the compressed copies |
| `TwoStepVectorIndexFactory` | Implements `IVectorIndexFactory`, from the options |
| `TwoStepLayout`, `CompressedVectors`, `CompressedPart`, `CompressedQuery` | Internal. How vectors are split, the blocks, the maximum, and the query's own compressed copy |
| `SignedByteDotProduct` | Internal. The byte comparison: one small, separately tested piece that picks the best instruction for the processor |
| `TwoStepIndexOptions` | The settings below |
| `IndexAwareSizeEstimator` | Adds the index's memory to any size estimator, in `Sizing/` |
| `UseTwoStepIndex()` | An extension method on `ISemdisCacheBuilder` in the `Semdis` package. Reads the options through the existing `ConfigureComponent` |

### Storage

- Per vector: one byte per dimension, plus six floats (step, error and length of each part) and 5 bytes of block overhead. That is 413 bytes at 384 dimensions and 1,565 at 1,536.
- Slices sit together in memory, and so do the rests, because step 1 reads only slices. The rest is padded to a multiple of 64 bytes, so the byte comparison needs no code for left-overs.
- **Fixed-size blocks, not one growing array.** Doubling one large array copies everything while the scope's write lock is held, and briefly needs both copies. A block holds 64 vectors, halved until its largest array is at most 80,000 bytes and its codes together at most 100,000: 64 up to 1,536 dimensions, 32 at 3,072. Every array stays out of .NET's large object heap, which is only cleaned up by a full garbage collection. More than 64 rows would not help: step 1 answers with one bit per row in a 64-bit mask.
- Drop a block as soon as it is empty. Keep no spare: allocating it again at a block boundary is cheap.
- **Small scopes stay on the flat scan** and keep no compressed copies, because there is nothing to gain. When a scope reaches the minimum size, compress all its vectors in that one write. Go back only below half the minimum, so a scope near the limit does not switch back and forth.
- Removing a slot moves the last vector into it, in every array, as the contract requires.

### Slice size

One third of the dimensions, rounded to a multiple of 64: 128 for 384, 256 for 768, 512 for 1,536. This was the best single rule across the three models. Vectors under 192 dimensions stay on the flat scan. So do vectors over about 25,000 dimensions, where even four rows make a large block. That also rules out overflow in the 32-bit sums of the byte comparison, which starts at 133,144 values.

### Processor support

| Processor | Instructions |
|---|---|
| ARM with dot product | `Dp.DotProduct`, as measured |
| x64 with AVX-VNNI | `AvxVnni` |
| x64 with AVX-512 | widen to 16 bits, then `Avx512BW.MultiplyAddAdjacent` |
| x64 with AVX2 | widen to 16 bits, then `Avx2.MultiplyAddAdjacent` |
| anything else | the flat scan, because a plain loop over bytes could be slower than today |

`AvxVnni` multiplies an unsigned byte by a signed one, so that version takes the absolute value of one side and moves its sign to the other. Compressed values stay within -127 to 127, never -128, so this is exact. The processor is detected automatically, so there is no setting for it.

### Counting memory

`MaxBytes` must include the compressed copies, or a cache could use a quarter more vector memory than allowed.

- `IVectorIndexFactory` gets a member with a default body, `long EstimateBytesPerVector(int dimensions) => 0`, so existing implementations keep working.
- `InMemoryStoreFactory`, which is outside the frozen engine, adds that amount to the size estimator's result, including for a custom estimator.
- Code that builds an `InMemoryStore` by hand must pass an estimator that counts it. The docs must say so.
- The amount counts from the first entry, even while a small scope is on the flat scan. That overcounts slightly, and means `MaxEntryBytes` can reject an entry it accepted before. The docs must say so. A sum too large for a `long` saturates, so it can never look small.
- The empty part of a scope's last block is not counted, because the estimator only sees single entries. It is less than one block, which is about 26 KB at 384 dimensions and 100 KB at 1,536 and 3,072, for each scope large enough to have compressed copies. With 1,000 such scopes that is up to 26 or 100 MB, and the docs say so.

Separately, today's estimate is 2 to 8% below the real heap size (measured at 384 and 1,536 dimensions). That gap exists without this change and is not fixed here.

### Settings

Under `Semdis:Caches:{name}:Components:TwoStepIndex`, or in code. Read once at startup.

| Setting | Default | Use |
|---|---|---|
| `Enabled` | `true` | Set to `false` on one server to return to the flat scan without a code change |
| `MinEntries` | 256, at least 128 | Scope size at which compressed copies start |
| `SliceDimensions` | automatic | For a model where one third is a poor fit: a multiple of 64. With bge at 0.80, 192 of 384 raised the gain from 5.7x to 8.7x, and lowered it at 0.90 and above |

Settings that may follow, each only when somebody needs it: a low-memory mode (slice only), and a memory cap as a share of the container's limit.

## Memory safety

| Requirement | How it is checked |
|---|---|
| No `unsafe` blocks, and `AllowUnsafeBlocks` stays off | Project settings |
| Bounds-checked code by default. `Unsafe` or `LoadUnsafe` only inside the byte comparison, only if a benchmark shows more than 10% to gain, and only after checking lengths | Review, and tests at every length and block edge |
| A lookup allocates nothing. Vectors over about 4,096 dimensions use a buffer from the shared array pool, which allocates one when it has none free | Allocation test |
| Lookups share no changing state, so many can run at once | Stress test with readers and a writer |
| Nothing keeps a removed vector or an emptied block reachable, so the next garbage collection can free it | Weak-reference and heap tests that force a collection |
| Counted memory is at least what the compressed copies use, apart from one partly filled block per scope | Heap test at several sizes |

## Tests

- **Same answer as the flat index** is the main one. Run random adds, replacements, removals, clears and expiries on both, and compare slot and score exactly after each step. Cover several dimensions, thresholds from 0.01 to 1, queries that are not unit length, tied scores, near-identical vectors, and scopes crossing the minimum size in both directions.
- **The maximum is never too low**: random and extreme vectors up to 4,096 dimensions, including all-equal values, two-level values that compress without error, one large value, a slice of zeros, and queries with very small and very large norms.
- **Every instruction version gives the same number** as a plain loop, including all values at plus and minus 127.
- **Two whole stores**, one with each index, get the same random operations and must give the same answers.
- **The conformance kit** runs with this index too. The kit uses 8 dimensions, which would go straight to the flat scan, so an adapter in the test project spreads them over 192 and starts compressed copies at the first entry. The product needs no switch for tests.
- **Deliberate breaks.** Each safety rule was removed once, to see a test fail: the error terms, the rounding of short queries, expiry before the limit, the copies on replace and remove, and releasing blocks.

## Order of work

1. **x64 benchmark. Still open.** It was meant to come first, but no x64 machine was available, so the index was built as opt-in and this gate moved to before a release recommends it on x64. It needs a real x64 machine. Emulation on a Mac is not valid for timing.
   - **Data anyone can rebuild:** Quora questions, as in `eval/Semdis.Eval`. Use the 29,000 or so from the dev split with MiniLM, bge-small and gte-modernbert-base, and 100,000 from the training split of the same download with MiniLM. **`--search` covers the first two models on the dev split. gte and the training split are still to be added.** The chat prompts in the table above are not in the repository.
   - **To pass:** at least 3x faster than today's scan at the median, and never slower at the 99th percentile, for every data set at thresholds 0.80, 0.90 and 0.95, with exactly the same answers. `--search` checks this.
   - **Each instruction set is judged alone.** AVX2 must pass, because nearly every x64 server has it. If it fails, change the design. If AVX-512 or AVX-VNNI is no faster than AVX2, leave it out.
   - Record the processor with the results. The runtime can switch newer instruction sets off through environment variables, so one modern machine can time several. Tests must report which ones they ran, because CI does not let us choose the processor: a version that did not run shows as skipped.
2. Build the index, options, memory counting and tests. **Done.**
3. Add flat against two-step to `benchmarks/Semdis.Benchmarks`, and record the results in [the benchmarks page](../../engineering/benchmarks.md). **Done, on ARM.**
4. Release it as opt-in. Making it the default is a separate, later decision.

Before merging: `eng/lint.sh` and CI pass on Linux, Windows and macOS, the public API files, changelog, configuration page and [index guide](../../extending/indexes-and-algorithms.md) are updated, and a [decision record](../../decisions/0018-two-step-index-is-opt-in-and-exact.md) explains the choice.

## Related

- [Indexes and algorithms](../../extending/indexes-and-algorithms.md)
- [Benchmarks](../../engineering/benchmarks.md)
- [ADR 0018: the two-step index is opt-in and exact](../../decisions/0018-two-step-index-is-opt-in-and-exact.md)
- [Cache engine](../../components/cache-engine/README.md)
- [The engine freeze](../../decisions/0007-core-engine-frozen-until-redesign.md)
