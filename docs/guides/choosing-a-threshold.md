# Choosing a threshold

**What this is:** measured numbers for the match threshold, from a real embedding model run through the cache, and how to get the same numbers for your own model and traffic. Read it before you pick `SimilarityThreshold` for a cache or `ServeSimilarityThreshold` for Serve mode. The short version: every threshold trades hits for wrong answers, no value removes wrong answers, and the numbers belong to one model on one dataset.

## The short answer

With all-MiniLM-L6-v2 on Quora question pairs:

- **Observe:** 0.80 to 0.85 is a reasonable start. It records two in three to three in four true paraphrases as would-be hits, so you can read the borderline ones. Wrong would-be hits cost nothing in Observe.
- **Serve:** 0.92 to 0.95, plus a [hit verifier](../components/chat-middleware/README.md#the-hit-verifier) when details matter. Even there, 2% to 5% of different-but-related questions still hit, and only a quarter to a third of paraphrases do.
- **Another model needs its own numbers.** bge-small-en-v1.5 scores everything higher: at 0.80 it wrongly hits 8.3% of unrelated questions, where all-MiniLM-L6-v2 wrongly hits 3.2%.

The table in the project README (0.90 as "a good first choice", 0.80 to 0.85 as "looser") points the right way but is too hopeful for this model. At 0.90 fewer than half of the reworded questions hit, and about 7% of related but different questions get the other question's answer.

## What was measured

| Item | Value |
|---|---|
| Model | [`sentence-transformers/all-MiniLM-L6-v2`](https://huggingface.co/sentence-transformers/all-MiniLM-L6-v2), revision `1110a243fdf4706b3f48f1d95db1a4f5529b4d41`, `onnx/model.onnx`, 384 dimensions. Licence Apache-2.0. |
| Second model | [`BAAI/bge-small-en-v1.5`](https://huggingface.co/BAAI/bge-small-en-v1.5), revision `5c38ec7c405ec4b44b94cc5a9bb96e735b38267a`, `onnx/model.onnx`, 384 dimensions. Licence MIT. |
| Dataset | Quora Question Pairs (QQP), dev split of the GLUE distribution (`QQP-clean.zip`, 40,430 labelled pairs). Licence: Quora released it under its own terms; the [GLUE dataset card](https://huggingface.co/datasets/nyu-mll/glue) refers users to that original licence, which is usually summarised as non-commercial use. Check the terms before you use it. The repo does not contain or redistribute it. |
| Sample | Experiment 1: 4,000 pairs (1,406 duplicates, 2,594 non-duplicates). Experiment 2: 2,000 stored questions and 3,000 lookups. |
| Seed | 42 |
| Date | 2026-12-21 |
| Hardware | Apple M1 Pro, 8 cores, 32 GB, macOS 15.7.4 (arm64), .NET 10.0.16 runtime (SDK 10.0.116), ONNX Runtime 1.32.0 on the CPU, Microsoft.ML.Tokenizers 3.0.0 |
| Command | `dotnet run -c Release --project eval/Semdis.Eval` (add `-- --model bge-small` for the second model) |
| Run time | About 40 seconds for all-MiniLM-L6-v2 and 2.5 minutes for bge-small-en-v1.5, build included |

## How it is measured

The harness is `eval/Semdis.Eval`. The solution build compiles it, but CI and the tests never run it, because it downloads files.

1. **Embedder.** It runs the model in process with ONNX Runtime and a tokenizer from Microsoft.ML.Tokenizers (BERT WordPiece for these two models). Each text gets `[CLS]` and `[SEP]` and is cut at the model's limit (256 word pieces for all-MiniLM-L6-v2, 512 for bge-small-en-v1.5). The token vectors are pooled the way each model's own pooling config says (mean for all-MiniLM-L6-v2, `[CLS]` for bge-small-en-v1.5), then scaled to length 1. It is wrapped as an `IEmbeddingGenerator<string, Embedding<float>>`, so the cache uses it like any other embedder. Code: `eval/Semdis.Eval/OnnxEmbeddingGenerator.cs` and `SentenceTokenizer.cs`.
2. **Downloads.** The model, the vocabulary and the dataset are downloaded on the first run into a `semdis-eval` folder under the system temp folder, from their official locations at pinned revisions. Every run checks each file against a SHA-256 pinned in `eval/Semdis.Eval/Constants/EvalConstants.cs` and stops if one differs.
3. **Sanity check.** Before measuring, it embeds sentences with known scores. The sentence-transformers quickstart publishes 0.6660 and 0.1046 for two of them with all-MiniLM-L6-v2; the harness must reproduce both within 0.001 or it stops. It reproduces them exactly. The bge-small-en-v1.5 scores were checked against an independent Python run (onnxruntime and the Hugging Face tokenizer) and match to four decimals.
4. **Through the cache.** Every score comes from the public API: `SemdisCache.Create`, `ForScope`, `SetAsync`, then `GetAsync`. The cache threshold is set to 0.000001, the smallest value it accepts, so every lookup returns its best match and that match's similarity. The real thresholds are applied afterwards to the recorded scores. `CacheLookupResult.Similarity` is 0 on a miss, so a best match at or below 0 is recorded as 0. That only happens to pairs far below any useful threshold. An exact text match reports 1, as it would in production.
5. **Sample.** A fixed seed shuffles the dev split and takes the first pairs, so a rerun on the same files gives the same numbers.

**Experiment 1, one stored question.** For each pair, store question 1 in a scope of its own, look up question 2, and record the score. A duplicate pair that scores at or above the threshold is a hit (recall counts these). A non-duplicate pair that does is a wrong hit (the false-hit rate counts these). QQP non-duplicates are not random: most pairs share a topic, so this is the hard case.

**Experiment 2, a populated cache.** Load 2,000 questions into one scope. Half come from duplicate pairs and are looked up with their held-out paraphrase. Half come from non-duplicate pairs and are looked up with the related but different question. Then 1,000 questions from topics with nothing loaded are looked up too. QQP labels are pairwise, so the harness joins them into groups (A same as B and B same as C makes one group), and a hit is correct only if the best match is in the query's own group. Each chosen pair uses up both of its groups, so no lookup has a second right answer in the scope.

## Results: all-MiniLM-L6-v2

**Experiment 1: one stored question, one lookup (4,000 pairs)**

| Threshold | Duplicates hit (recall) | Non-duplicates hit (false-hit rate) | Precision of hits |
|---:|---:|---:|---:|
| 0.70 | 1320 / 1406 (93.9%) | 960 / 2594 (37.0%) | 57.9% |
| 0.74 | 1262 / 1406 (89.8%) | 794 / 2594 (30.6%) | 61.4% |
| 0.80 | 1092 / 1406 (77.7%) | 556 / 2594 (21.4%) | 66.3% |
| 0.84 | 929 / 1406 (66.1%) | 406 / 2594 (15.7%) | 69.6% |
| 0.86 | 839 / 1406 (59.7%) | 310 / 2594 (12.0%) | 73.0% |
| 0.88 | 736 / 1406 (52.3%) | 237 / 2594 (9.1%) | 75.6% |
| 0.90 | 602 / 1406 (42.8%) | 172 / 2594 (6.6%) | 77.8% |
| 0.92 | 476 / 1406 (33.9%) | 116 / 2594 (4.5%) | 80.4% |
| 0.93 | 417 / 1406 (29.7%) | 90 / 2594 (3.5%) | 82.2% |
| 0.95 | 310 / 1406 (22.0%) | 53 / 2594 (2.0%) | 85.4% |
| 0.97 | 174 / 1406 (12.4%) | 21 / 2594 (0.8%) | 89.2% |
| 0.99 | 50 / 1406 (3.6%) | 5 / 2594 (0.2%) | 90.9% |

**Experiment 2: one populated scope (2,000 stored; 1,000 paraphrase, 1,000 related and 1,000 unrelated lookups)**

| Threshold | Paraphrase: correct hit | Paraphrase: wrong hit | Paraphrase: miss | Related: wrong hit | Unrelated: wrong hit | Precision of hits |
|---:|---:|---:|---:|---:|---:|---:|
| 0.70 | 89.6% | 5.7% | 4.7% | 40.7% | 9.1% | 61.8% |
| 0.80 | 76.1% | 3.6% | 20.3% | 22.1% | 3.2% | 72.5% |
| 0.84 | 66.3% | 2.4% | 31.3% | 15.5% | 1.8% | 77.1% |
| 0.86 | 61.4% | 2.1% | 36.5% | 12.7% | 1.6% | 78.9% |
| 0.88 | 53.4% | 1.6% | 45.0% | 9.6% | 1.2% | 81.2% |
| 0.90 | 44.8% | 0.8% | 54.4% | 7.3% | 1.1% | 83.0% |
| 0.92 | 35.7% | 0.2% | 64.1% | 5.3% | 0.3% | 86.0% |
| 0.93 | 32.0% | 0.2% | 67.8% | 4.3% | 0.2% | 87.2% |
| 0.95 | 22.9% | 0.2% | 76.9% | 2.2% | 0.1% | 90.2% |
| 0.97 | 12.9% | 0.0% | 87.1% | 1.0% | 0.0% | 92.8% |
| 0.99 | 3.9% | 0.0% | 96.1% | 0.3% | 0.0% | 92.9% |

The harness prints every threshold from 0.70 to 0.99 (every 0.02 up to 0.90, then every 0.01) and writes them to CSV files.

**Check against the whole dev split.** The same run over all 40,430 pairs (`-- --pairs 40430`, about 5 minutes) agrees with the 4,000-pair sample within 1.5 points:

| Threshold | Recall, 4,000 pairs | Recall, 40,430 pairs | False-hit rate, 4,000 pairs | False-hit rate, 40,430 pairs |
|---:|---:|---:|---:|---:|
| 0.80 | 77.7% | 76.7% | 21.4% | 20.8% |
| 0.86 | 59.7% | 58.0% | 12.0% | 11.5% |
| 0.90 | 42.8% | 42.2% | 6.6% | 6.5% |
| 0.95 | 22.0% | 20.8% | 2.0% | 1.9% |

## Results: bge-small-en-v1.5

Same sample, seed and method. Selected rows:

| Threshold | Exp. 1 recall | Exp. 1 false-hit rate | Exp. 2 paraphrase correct | Exp. 2 related wrong | Exp. 2 unrelated wrong | Exp. 2 precision |
|---:|---:|---:|---:|---:|---:|---:|
| 0.80 | 93.5% | 37.6% | 91.0% | 39.7% | 8.3% | 63.2% |
| 0.86 | 77.5% | 21.1% | 78.6% | 22.0% | 2.8% | 73.3% |
| 0.90 | 57.9% | 10.9% | 60.8% | 12.0% | 1.0% | 80.1% |
| 0.92 | 48.3% | 7.1% | 50.8% | 7.9% | 0.5% | 84.4% |
| 0.95 | 29.9% | 2.6% | 32.2% | 3.9% | 0.1% | 88.5% |
| 0.97 | 17.4% | 1.0% | 19.0% | 1.4% | 0.0% | 92.7% |

This model's scores sit higher (its model card says they fall mostly between 0.6 and 1), so the same number means less. At equal wrong-hit rates the two models are close: all-MiniLM-L6-v2 at 0.90 and bge-small-en-v1.5 at 0.92 both wrongly hit about 7% to 8% of related questions, and hit 45% and 51% of paraphrases. A threshold copied from one model to the other would be wrong.

## How to read the tables

- **Recall** (experiment 1) and **paraphrase: correct hit** (experiment 2): how many reworded questions the cache answers. Higher saves more calls.
- **False-hit rate** and **related: wrong hit**: how often a different question that shares a topic gets the stored answer. This is the risk that matters, because real traffic is full of near neighbours ("rings once" against "rings twice").
- **Unrelated: wrong hit**: a different question on another topic. It falls fast: about 1% or less from 0.90 up, for both models.
- **Paraphrase: wrong hit**: the question had a stored paraphrase, but a different stored question scored higher. It is rare.
- **Precision of hits**: the share of all hits that were right. It depends on the mix of traffic. Experiment 1 uses the dataset's mix (35% duplicates). Experiment 2 uses equal numbers of the three kinds. Your traffic will differ, so use the rates, not the precision, to compare thresholds.

With 1,406 duplicates and 2,594 non-duplicates, a rate near 50% is accurate to about 2.6 points either way (95% interval), and a rate near 5% to about 0.8 points.

## Why no threshold is clean

Above 0.95, 53 non-duplicate pairs still hit in experiment 1. Reading the first 25 by hand:

- **About half are label errors.** "What are some easy ways to make money?" and "What are some easy ways of making money?" (0.987) are labelled different. So are "How can I overcome regret?" and "How do you overcome regret?".
- **The other half differ in one word, number or name.** "rings twice" against "rings once" (0.971), a "2 day" against a "3 days" tour plan (0.978), "Greene County" against "Stone County" (0.964), "lower crime" against "higher crime" (0.977), "How can you inspire me?" against "How can I inspire you?" (0.978).

An embedding model places these as close as true paraphrases, so raising the threshold cannot separate them. That is what the hit verifier and `ServeSimilarityThreshold` in the chat middleware are for: serve only above a high bar, and check what is served when a wrong number or name would hurt. For numbers and negation in English there is a [verifier without a model call](../components/chat-middleware/README.md#numbers-and-negation).

## Limits of these numbers

- **QQP labels are noisy.** The examples above show it. Label errors push the measured precision down at high thresholds and the measured recall down at low ones. The true numbers are somewhat better than shown, by an amount these runs cannot tell.
- **all-MiniLM-L6-v2 was trained on Quora duplicates.** Its model card lists 103,663 "Quora Question Triplets" in its training data. Some dev questions may be near what it saw, so its numbers may be better than on traffic it never saw. The bge-small-en-v1.5 card does not list its training data in that detail, so this was not checked for it.
- **QQP is not your traffic.** These are short, English, general-interest questions. Support questions, code questions or other languages will score differently.
- **Only two small models were measured.** Larger or hosted models were not run. The harness can also run gte-modernbert-base, but its thresholds have not been measured.
- **One run per model.** The seed fixes the sample; another seed gives slightly different numbers within the intervals above.

## Run it again

```sh
dotnet run -c Release --project eval/Semdis.Eval
```

Options, all optional:

| Option | Default | What it does |
|---|---|---|
| `--model minilm`, `--model bge-small` or `--model gte-modernbert-base` | `minilm` | Which built-in model to run. |
| `--pairs N` | 4000 | Pairs in experiment 1. The dev split has 40,430. |
| `--populated N` | 2000 | Questions loaded in experiment 2 (half paraphrase targets, half related). |
| `--seed N` | 42 | The sampling seed. |
| `--split dev` or `--split train` | `dev` | Which split of QQP to read. All numbers on this page use the dev split. The training split is for a `--search` above the 73,000 or so different questions of the dev split. |
| `--data file.tsv` | the QQP split above | Your own labelled pairs: a tab-separated file with a header row naming `question1`, `question2` and `is_duplicate` (1 or 0), and optionally `qid1` and `qid2`. |
| `--out dir` | `artifacts/eval` | Where the CSV files go: `pairs-thresholds.csv`, `pairs-scores.csv` (every pair's score) and `populated-thresholds.csv`. |
| `--cache dir` | `semdis-eval` under the temp folder | Where the model, the dataset and the vectors of `--search` are kept between runs. |
| `--search N` | off | Instead of the threshold experiments, compare the speed and the answers of the flat scan, the [two-step index](../extending/indexes-and-algorithms.md#the-two-step-index) and the [HNSW index](../extending/indexes-and-algorithms.md#the-hnsw-index) on N questions (at least 1,000). |

The first run downloads about 90 MB (all-MiniLM-L6-v2), 130 MB (bge-small-en-v1.5) or 600 MB (gte-modernbert-base), plus 42 MB of dataset. Later runs are offline.

**Your own traffic is the best dataset.** Run Observe mode with `CaptureText` on for a while, collect the pairs that would have hit (`Question` and `MatchedQuestion` on the [outcome](../components/chat-middleware/README.md#observers-and-outcomes)), label a few hundred by hand (same question or not), and pass them with `--data`. These are real users' words: keep the file as safe as the cache, and turn `CaptureText` off again. The tables then describe your users, not Quora's. To get one threshold from the same labels, without running a model again, see the next section.

**Another model.** For another BERT or ModernBERT ONNX model, add an `EmbeddingModel` entry (repository, revision, checksums, tokenizer, dimensions, token limit, pooling, and similarities its authors publish) in `eval/Semdis.Eval/EmbeddingModel.cs` and its constants. For a hosted model, such as an OpenAI or Azure OpenAI embedding model, replace the `OnnxEmbeddingGenerator` in `eval/Semdis.Eval/Program.cs` with that provider's `IEmbeddingGenerator<string, Embedding<float>>` from its Microsoft.Extensions.AI package. The experiments take any embedder. This was left out on purpose: it needs a key and costs money per run.

## How close were the misses

A hit tells its similarity. To learn whether the threshold is too high, look at the misses: set `NearMissFloor` in the chat options, for example to 0.60 with a cache threshold of 0.80, and read the metric `semdis.chat.near_miss.similarity`. If most near misses are far below the threshold, a lower one finds little more. If many are just below it, lower the threshold **in Observe mode** and check those would-be hits as described next. The number says how many more would match, not whether they would be right. See [near misses](../components/chat-middleware/README.md#near-misses).

## Calibrate with your own traffic

`ThresholdCalibrator` (`src/Semdis/Calibration/`) reads would-be hits that you checked by hand, and returns the lowest threshold at which wrong hits are rare enough. Rare enough is a number you choose.

1. **Collect.** Run Observe mode with a low cache threshold, such as 0.80, and turn on [`CaptureReviewSamples`](../components/chat-middleware/README.md#review-samples). Each would-be hit by meaning then has both questions, both answers and the similarity. An observer saves them:

   ```csharp
   services.AddSemdisChat("faq", configure: chat => chat
       .Configure(o =>
       {
           o.CaptureReviewSamples = true;
           o.MaxCapturedChars = 4096; // an answer that is cut can mislead whoever checks it
       })
       .AddObserver(new ReviewObserver(samples.Writer)));

   public class ReviewObserver(ChannelWriter<ChatReviewSample> samples) : ISemdisChatObserver
   {
       // Called during the request, so it only hands the sample over. A background service reads the channel and saves the samples.
       public void OnOutcome(in ChatCacheOutcome outcome)
       {
           if (outcome.Review is { } sample)
           {
               samples.TryWrite(sample);
           }
       }
   }
   ```

   Save every sample, or a random share of them (`Random.Shared.NextDouble() < 0.1`), over a week or two, not from one short burst. Keep the repeats. **The samples hold the words of your users, and a cached question and answer can be from another user than the new question.** Keep them as safe as the cache, show them only to people who may read both, and turn the option off when you have enough.
2. **Label.** For each sample, decide whether `MatchedAnswer` also answers `Question`. The fresh `Answer` helps to see it: the two may use other words, but must not say different things. Label the whole random sample, also the easy ones. A pair that comes up again with the same cached answer needs no second look, but it stays in the list each time.
3. **Calibrate.** Pass the labels, the threshold the cache had, and the highest wrong rate you accept:

   ```csharp
   LabelledMatch[] labels = [.. checkedSamples.Select(item => new LabelledMatch(item.Sample.Similarity, item.IsRight))];
   ThresholdCalibration result = new ThresholdCalibrator().Calibrate(labels, observedThreshold: 0.80f, maxWrongRate: 0.02);
   Console.WriteLine(result.Status switch
   {
       ThresholdCalibrationStatus.Found => $"Serve from {result.Threshold}: at most {result.WrongRateUpperBound:P1} wrong, keeps {result.HitsKept:P0} of the hits",
       ThresholdCalibrationStatus.NotEnoughData => $"Label at least {result.MatchesNeeded} would-be hits; you have {result.Matches}",
       _ => "No threshold could be shown to be safe: too many hits were wrong, or more labels are needed",
   });
   ```

4. **Use it.** Set the result as `ServeSimilarityThreshold`, and leave the cache's own `SimilarityThreshold` as it is. If you use the cache without the chat middleware, the result is your `SimilarityThreshold`.

**What the result means.** The wrong rate is the number of wrong hits divided by all hits by meaning at or above the threshold. It is not a share of all requests. If your labels are a random sample, the chance that the true wrong rate at the returned threshold is above your limit is at most 5%. Pass `confidence` to change that.

**How many labels you need** when none of them is wrong, at 95%:

| Observed threshold | At most 1% wrong | 2% | 5% | 10% |
|---|---:|---:|---:|---:|
| 0.70 | 637 | 317 | 125 | 61 |
| 0.80 | 597 | 297 | 117 | 57 |
| 0.90 | 528 | 263 | 104 | 51 |

These count the hits at or above the threshold that is returned, so you usually need more in total. Wrong hits also raise the number. For 0.80 and a limit of 2%, 500 hits may have 1 wrong one, 1,000 may have 8, and 2,000 may have 23. The calibrator is careful, because it tries many thresholds and corrects for that ([ADR 0033](../decisions/0033-the-calibrator-corrects-for-trying-many-thresholds.md)). With more labels it can return a lower threshold and keep more hits.

**It is only as good as the labels.** The calibrator cannot check these points:

- **The sample is random.** If you label only the pairs that look doubtful, or only the clear ones, the result means nothing.
- **Some hits have no sample.** An answer that was cut off, or that the admission policy refuses for another reason, gives none. That is fair as long as it happens as often with right matches as with wrong ones.
- **Repeats are kept.** The wrong rate counts every hit, and a popular wrong pair is wrong each time it is served. If it came up 100 times in the sample, pass it 100 times. Without the repeats, an unsafe threshold can look safe.
- **The matches are independent.** Matches from one short burst often have one cause, such as an outage that everybody asks about. A random sample from a longer time avoids that.
- **The labels are right.** A wrong label moves the result up or down.
- **The future looks like the sample.** Calibrate again after a change of model, prompt, knowledge or traffic.
- **Observe is not exactly Serve.** In Observe a would-be hit stores nothing, so a low threshold also changes what is in the cache. In Serve, with the higher threshold, more answers are stored and other matches appear. Treat the result as a good estimate, and keep checking a sample of what is served.

## Related

- [Project README: choosing the match threshold](../../README.md#choosing-the-match-threshold)
- [Chat middleware: Serve mode and the hit verifier](../components/chat-middleware/README.md)
- [Plugging in your own embedder](../extending/embedders.md)
- [ADR 0033: the calibrator corrects for trying many thresholds](../decisions/0033-the-calibrator-corrects-for-trying-many-thresholds.md)
- [Benchmarks](../engineering/benchmarks.md)
- [Guides](README.md)
