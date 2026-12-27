using System.Globalization;
using System.IO.Compression;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Eval;
using Semdis.Eval.Constants;
using Semdis.InMemory.Indexing;

// Measures, with a real embedding model, how often Semdis hits true paraphrases and wrongly hits different questions at each threshold.
// See docs/guides/choosing-a-threshold.md. Never run by CI or the tests: it downloads a model and a dataset.
Dictionary<string, string> options = ParseOptions(args);
EmbeddingModel model = Option(options, EvalConstants.Options.Model, EvalConstants.Models.MiniLmName) switch
{
    EvalConstants.Models.MiniLmName => EmbeddingModel.MiniLm,
    EvalConstants.Models.BgeName => EmbeddingModel.BgeSmall,
    EvalConstants.Models.GteName => EmbeddingModel.GteModernBertBase,
    _ => throw new ArgumentException(EvalConstants.Output.Usage, nameof(args)),
};
int pairCount = int.Parse(Option(options, EvalConstants.Options.Pairs, EvalConstants.Defaults.Pairs.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
int populatedCount = int.Parse(Option(options, EvalConstants.Options.Populated, EvalConstants.Defaults.Populated.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
int seed = int.Parse(Option(options, EvalConstants.Options.Seed, EvalConstants.Defaults.Seed.ToString(CultureInfo.InvariantCulture)), CultureInfo.InvariantCulture);
string cacheFolder = Option(options, EvalConstants.Options.Cache, Path.Combine(Path.GetTempPath(), EvalConstants.Defaults.CacheFolder));
string outputFolder = Option(options, EvalConstants.Options.Out, EvalConstants.Defaults.OutputFolder);
options.TryGetValue(EvalConstants.Options.Data, out string? dataFile);
string split = Option(options, EvalConstants.Options.Split, EvalConstants.Dataset.DevSplit);
if (split is not (EvalConstants.Dataset.DevSplit or EvalConstants.Dataset.TrainSplit))
{
    throw new ArgumentException(EvalConstants.Output.Usage, nameof(args));
}

// 1. Model, tokenizer and dataset: downloaded once, checked against the pinned SHA-256 every run.
using var http = new HttpClient();
http.DefaultRequestHeaders.UserAgent.ParseAdd(EvalConstants.Defaults.UserAgent);
string modelFolder = Path.Combine(cacheFolder, model.Name, model.Revision);
string modelPath = await Downloads.GetVerifiedAsync(http, model.FileUrl(EvalConstants.Models.ModelFile), model.ModelSha256, Path.Combine(modelFolder, "model.onnx"), CancellationToken.None).ConfigureAwait(false);
string tokenizerPath = await Downloads.GetVerifiedAsync(http, model.FileUrl(model.Tokenizer.Name), model.Tokenizer.Sha256, Path.Combine(modelFolder, model.Tokenizer.Name), CancellationToken.None).ConfigureAwait(false);
List<QuestionPair> allPairs;
string datasetName;
if (dataFile is null)
{
    string zipPath = await Downloads.GetVerifiedAsync(http, new Uri(EvalConstants.Dataset.ZipUrl), EvalConstants.Dataset.ZipSha256, Path.Combine(cacheFolder, EvalConstants.Dataset.ZipFile), CancellationToken.None).ConfigureAwait(false);
    ZipArchive zip = await ZipFile.OpenReadAsync(zipPath, CancellationToken.None).ConfigureAwait(false);
    await using (zip.ConfigureAwait(false))
    {
        using var reader = new StreamReader(await zip.GetEntry(string.Format(CultureInfo.InvariantCulture, EvalConstants.Dataset.s_entryFormat, split))!.OpenAsync(CancellationToken.None).ConfigureAwait(false));
        allPairs = QuestionPairs.Read(reader);
    }

    datasetName = string.Format(CultureInfo.InvariantCulture, EvalConstants.Dataset.s_nameFormat, split) + ", SHA-256 " + EvalConstants.Dataset.ZipSha256;
}
else
{
    using StreamReader reader = File.OpenText(dataFile);
    allPairs = QuestionPairs.Read(reader);
    datasetName = Path.GetFileName(dataFile);
}

using var embedder = new OnnxEmbeddingGenerator(model, modelPath, model.Tokenizer.Load(tokenizerPath));

// 2. Sanity check: a paraphrase must score well above unrelated text. A model with published scores must also match them.
float Similarity(string a, string b) => TensorPrimitives.Dot(embedder.Embed(a), embedder.Embed(b));
float weatherSunny = Similarity(EvalConstants.Sanity.Weather, EvalConstants.Sanity.Sunny);
float weatherStadium = Similarity(EvalConstants.Sanity.Weather, EvalConstants.Sanity.Stadium);
float resetForgot = Similarity(EvalConstants.Sanity.Reset, EvalConstants.Sanity.Forgot);
float resetWeather = Similarity(EvalConstants.Sanity.Reset, EvalConstants.Sanity.Weather);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Sanity: weather/sunny {weatherSunny:F4}, weather/stadium {weatherStadium:F4}, password paraphrase {resetForgot:F4}, password/weather {resetWeather:F4}"));
bool publishedMismatch = false;
foreach (PublishedSimilarity published in model.PublishedSimilarities)
{
    float measured = Similarity(published.First, published.Second);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Published {published.Similarity:F4}, measured {measured:F4}: {published.First} / {published.Second}"));
    publishedMismatch |= MathF.Abs(measured - published.Similarity) > EvalConstants.Sanity.Tolerance;
}

if (publishedMismatch || resetForgot <= resetWeather || weatherSunny <= weatherStadium)
{
    await Console.Error.WriteLineAsync("Sanity check failed: the embedder does not behave like the reference model. No results were produced.").ConfigureAwait(false);
    return 1;
}

// --search N compares the vector indexes on N questions instead of running the threshold experiments.
if (options.TryGetValue(EvalConstants.Options.Search, out string? searchCount))
{
    return await CompareSearchAsync(int.Parse(searchCount, CultureInfo.InvariantCulture)).ConfigureAwait(false);
}

// 3. A fixed-seed sample. The two experiments draw from one seeded source, in a fixed order.
#pragma warning disable S2245, CA5394 // A seeded sample for reproducible runs, not security.
var random = new Random(seed);
#pragma warning restore S2245, CA5394
QuestionPair[] shuffled = [.. allPairs];
random.Shuffle(shuffled);
QuestionPair[] sample = shuffled[..Math.Min(pairCount, shuffled.Length)];

// The near-zero threshold makes every lookup report its best match; the real thresholds are applied afterwards.
ISemdisCache cache = SemdisCache.Create(embedder, EvalConstants.Defaults.ObserveEverythingThreshold);
float[] scores = await Experiments.RunPairsAsync(cache, sample).ConfigureAwait(false);
List<PopulatedLookup> lookups = await Experiments.RunPopulatedAsync(SemdisCache.Create(embedder, EvalConstants.Defaults.ObserveEverythingThreshold), allPairs, populatedCount, random).ConfigureAwait(false);

// 4. Report.
(string pairsMarkdown, string pairsCsv) = Report.Pairs(sample, scores);
(string populatedMarkdown, string populatedCsv) = Report.Populated(lookups);
int duplicates = sample.Count(p => p.IsDuplicate);
Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""

    Model: {model.Id} at revision {model.Revision} ({(model.ClsPooling ? "CLS" : "mean")} pooling, L2-normalised, ONNX Runtime CPU)
    Dataset: {datasetName}, {allPairs.Count} pairs
    Seed: {seed}. Date (UTC): {TimeProvider.System.GetUtcNow():yyyy-MM-dd}
    Machine: {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {Environment.ProcessorCount} logical cores, {RuntimeInformation.FrameworkDescription}
    Command: dotnet run -c Release --project eval/Semdis.Eval -- {string.Join(' ', args)}

    ## Experiment 1: one stored question, one lookup ({sample.Length} pairs, {duplicates} duplicates, {sample.Length - duplicates} non-duplicates)

    {pairsMarkdown}
    ## Experiment 2: one populated scope ({lookups.Count(l => l.Kind != LookupKind.Unrelated)} stored questions; {lookups.Count(l => l.Kind == LookupKind.Paraphrase)} paraphrase, {lookups.Count(l => l.Kind == LookupKind.Related)} related and {lookups.Count(l => l.Kind == LookupKind.Unrelated)} unrelated lookups)

    {populatedMarkdown}
    """));

Directory.CreateDirectory(outputFolder);
await File.WriteAllTextAsync(Path.Combine(outputFolder, EvalConstants.Output.PairsCsv), pairsCsv).ConfigureAwait(false);
await File.WriteAllTextAsync(Path.Combine(outputFolder, EvalConstants.Output.PairsScoresCsv), Report.PairScores(sample, scores)).ConfigureAwait(false);
await File.WriteAllTextAsync(Path.Combine(outputFolder, EvalConstants.Output.PopulatedCsv), populatedCsv).ConfigureAwait(false);
Console.WriteLine($"CSV files written to {Path.GetFullPath(outputFolder)}");
return 0;

async Task<int> CompareSearchAsync(int count)
{
    string[] questions = [.. allPairs.SelectMany(p => new[] { p.Question1, p.Question2 }).Distinct(StringComparer.Ordinal).Take(count)];
    if (questions.Length < Math.Max(count, EvalConstants.SearchGate.MinQuestions) || !TwoStepVectorIndexFactory.IsHardwareSupported)
    {
        await Console.Error.WriteLineAsync(TwoStepVectorIndexFactory.IsHardwareSupported ? EvalConstants.SearchGate.TooFew : EvalConstants.SearchGate.NotSupported).ConfigureAwait(false);
        return 1;
    }

    float[][] vectors = VectorFile.LoadOrCreate(modelFolder, questions, model.Dimensions, embedder.Embed);
    embedder.Dispose(); // its worker threads would disturb the timing
    (string table, bool passed) = SearchComparison.Run(vectors);
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"""

        Model: {model.Id}. Data: {datasetName}
        Machine: {RuntimeInformation.OSDescription}, {RuntimeInformation.ProcessArchitecture}, {RuntimeInformation.FrameworkDescription}

        {table}
        {(passed ? "PASS" : "FAIL")} (two-step index): at least {EvalConstants.SearchGate.RequiredSpeedup}x at the median, no slower at the 99th percentile, no different answers.
        """));
    return passed ? 0 : 1;
}

static Dictionary<string, string> ParseOptions(string[] args)
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 0; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || !args[i].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException(EvalConstants.Output.Usage, nameof(args));
        }

        options[args[i]] = args[i + 1];
    }

    return options;
}

static string Option(Dictionary<string, string> options, string name, string fallback) => options.TryGetValue(name, out string? value) ? value : fallback;
