using System.Text;

namespace Semdis.Eval.Constants;

/// <summary>Every fixed value of the evaluation harness: download locations, pinned checksums, defaults and output text.</summary>
internal static class EvalConstants
{
    /// <summary>The built-in embedding models. Files come from each model's own Hugging Face repository at a pinned revision.</summary>
    internal static class Models
    {
        internal const string MiniLmName = "minilm";
        internal const string MiniLmId = "sentence-transformers/all-MiniLM-L6-v2";
        internal const string MiniLmRevision = "1110a243fdf4706b3f48f1d95db1a4f5529b4d41";
        internal const string MiniLmModelSha256 = "6fd5d72fe4589f189f8ebc006442dbb529bb7ce38f8082112682524616046452";

        /// <summary>The sentence-transformers max_seq_length for this model: longer input is cut to 256 word pieces.</summary>
        internal const int MiniLmMaxTokens = 256;
        internal const int MiniLmDimensions = 384;

        internal const string BgeName = "bge-small";
        internal const string BgeId = "BAAI/bge-small-en-v1.5";
        internal const string BgeRevision = "5c38ec7c405ec4b44b94cc5a9bb96e735b38267a";
        internal const string BgeModelSha256 = "828e1496d7fabb79cfa4dcd84fa38625c0d3d21da474a00f08db0f559940cf35";
        internal const int BgeMaxTokens = 512;
        internal const int BgeDimensions = 384;

        internal const string GteName = "gte-modernbert-base";
        internal const string GteId = "Alibaba-NLP/gte-modernbert-base";
        internal const string GteRevision = "e7f32e3c00f91d699e8c43b53106206bcc72bb22";
        internal const string GteModelSha256 = "947f31df7effaeec4edb57c50e4ed7e0f2034d9336063f92615b92e3e0d24d78";
        internal const string GteVocabSha256 = "6c8aaa9a542084f2457eab775d4eeb51f92a70c0fd9de28d5edb0ddec3c08d30";
        internal const int GteMaxTokens = 8192;
        internal const int GteDimensions = 768;

        /// <summary>all-MiniLM-L6-v2 and bge-small-en-v1.5 use the same uncased BERT WordPiece vocabulary file.</summary>
        internal const string VocabSha256 = "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3";

        internal static readonly CompositeFormat s_urlFormat = CompositeFormat.Parse("https://huggingface.co/{0}/resolve/{1}/{2}");
        internal const string ModelFile = "onnx/model.onnx";
        internal const string VocabFile = "vocab.txt";
        internal const string TokenizerJsonFile = "tokenizer.json";
        internal const string InputIds = "input_ids";
        internal const string AttentionMask = "attention_mask";
        internal const string TokenTypeIds = "token_type_ids";
        internal const string HiddenStateOutput = "last_hidden_state";
    }

    /// <summary>The parts of a Hugging Face <c>tokenizer.json</c> file.</summary>
    internal static class TokenizerJson
    {
        internal const string Model = "model";
        internal const string Vocabulary = "vocab";
        internal const string Merges = "merges";
        internal const string AddedTokens = "added_tokens";
        internal const string Content = "content";
        internal const string Id = "id";
        internal const string StartToken = "[CLS]";
        internal const string EndToken = "[SEP]";

        /// <summary>The word split of GPT-2, which the file only names: its pre-tokenizer is <c>ByteLevel</c> with <c>use_regex</c>.</summary>
        internal const string WordPattern = @"'s|'t|'re|'ve|'m|'ll|'d| ?\p{L}+| ?\p{N}+| ?[^\s\p{L}\p{N}]+|\s+(?!\S)|\s+";
        internal const int WordPatternTimeoutMilliseconds = 5000;
    }

    /// <summary>The labelled splits of the Quora Question Pairs from the GLUE distribution.</summary>
    internal static class Dataset
    {
        internal static readonly CompositeFormat s_nameFormat = CompositeFormat.Parse("Quora Question Pairs (GLUE QQP {0} split)");
        internal const string ZipUrl = "https://dl.fbaipublicfiles.com/glue/data/QQP-clean.zip";
        internal const string ZipSha256 = "40e7c862c04eb26ee04b67fd900e76c45c6ba8e6d8fab4f8f1f8072a1a3fbae0";
        internal const string ZipFile = "QQP-clean.zip";
        internal const string DevSplit = "dev";
        internal const string TrainSplit = "train";
        internal static readonly CompositeFormat s_entryFormat = CompositeFormat.Parse("QQP/{0}.tsv");
        internal const string Question1Column = "question1";
        internal const string Question2Column = "question2";
        internal const string LabelColumn = "is_duplicate";
        internal const string Qid1Column = "qid1";
        internal const string Qid2Column = "qid2";
        internal const string DuplicateLabel = "1";
    }

    /// <summary>Defaults for the command-line options.</summary>
    internal static class Defaults
    {
        internal const int Seed = 42;
        internal const int Pairs = 4000;
        internal const int Populated = 2000;
        internal const string CacheFolder = "semdis-eval";
        internal const string OutputFolder = "artifacts/eval";
        internal const string UserAgent = "semdis-eval/1.0";

        /// <summary>
        /// The cache threshold for the runs: the smallest value the cache accepts, so every lookup reports the best match's
        /// similarity and the real thresholds are applied afterwards. A best match at or below 0 is a miss and is recorded as 0.
        /// </summary>
        internal const float ObserveEverythingThreshold = 1e-6f;
    }

    /// <summary>The thresholds in the report: every 0.02 from 0.70 to 0.90, then every 0.01 up to 0.99.</summary>
    internal static readonly float[] s_thresholds =
        [0.70f, 0.72f, 0.74f, 0.76f, 0.78f, 0.80f, 0.82f, 0.84f, 0.86f, 0.88f, 0.90f, 0.91f, 0.92f, 0.93f, 0.94f, 0.95f, 0.96f, 0.97f, 0.98f, 0.99f];

    /// <summary>Command-line option names.</summary>
    internal static class Options
    {
        internal const string Model = "--model";
        internal const string Pairs = "--pairs";
        internal const string Populated = "--populated";
        internal const string Seed = "--seed";
        internal const string Data = "--data";
        internal const string Split = "--split";
        internal const string Out = "--out";
        internal const string Cache = "--cache";
        internal const string Search = "--search";
    }

    /// <summary>The comparison of the vector indexes.</summary>
    internal static class SearchGate
    {
        internal const int Queries = 200;
        internal const int Rounds = 3;

        /// <summary>How long each index runs before it is timed. The runtime first runs slow code and replaces it within a few hundred milliseconds of use.</summary>
        internal static readonly TimeSpan s_warmUp = TimeSpan.FromSeconds(1);

        /// <summary>The go/no-go gate of the two-step index: this much faster at the median in every row.</summary>
        internal const double RequiredSpeedup = 3;

        internal static readonly float[] s_searchThresholds = [0.80f, 0.90f, 0.95f];
        internal const string TableHeader = "| Vectors | Threshold | Hits | Flat scan, us (p99) | Two-step, us (p99) | Speed-up | Different answers | HNSW, us (p99) | HNSW, different answers |\n|---|---:|---:|---:|---:|---:|---:|---:|---:|\n";
        internal const string WritesHeader = "\n| Index | Insert, us (p99) | Removal, us (p99) | Finds the nearest entry, however far |\n|---|---:|---:|---:|\n";

        /// <summary>The smallest scope the HNSW index accepts for a graph, so it is measured, and not the scan it uses below its minimum.</summary>
        internal const int HnswMinEntries = 128;

        internal const int Writes = 2000;

        /// <summary>A prime far from any vector count, so the removed slots are spread over the index.</summary>
        internal const long SlotStride = 1_000_003;
        internal const string NotSupported = "This processor has no fast byte instructions, so the two-step index falls back to the flat scan. Nothing to compare.";
        internal const string TooFew = "--search N needs N different questions in the data, and at least 1000. The dev split has about 73,000; --split train has about 494,000.";
        internal const int MinQuestions = 1000;
    }

    /// <summary>The scope fields the runs use. Each pair in experiment 1 gets its own request context.</summary>
    internal static class Scope
    {
        internal const string TenantId = "eval";
        internal const string AuthorizationScope = "public";
        internal const string KnowledgeRevision = "qqp";
        internal const string PairContextPrefix = "pair-";
        internal const string PopulatedContext = "populated";
    }

    /// <summary>Texts with known similarities. Published for all-MiniLM-L6-v2: the sentence-transformers quickstart. Published for gte-modernbert-base: its model card.</summary>
    internal static class Sanity
    {
        internal const string Weather = "The weather is lovely today.";
        internal const string Sunny = "It's so sunny outside!";
        internal const string Stadium = "He drove to the stadium.";
        internal const string Reset = "How do I reset my password?";
        internal const string Forgot = "I forgot my password, how can I change it?";
        internal const float PublishedWeatherSunny = 0.6660f;
        internal const float PublishedWeatherStadium = 0.1046f;
        internal const string China = "what is the capital of China?";
        internal const string QuickSort = "how to implement quick sort in python?";
        internal const string Beijing = "Beijing";
        internal const string Sorting = "sorting algorithms";
        internal const float PublishedChinaQuickSort = 0.4289f;
        internal const float PublishedChinaBeijing = 0.7131f;
        internal const float PublishedChinaSorting = 0.3366f;
        internal const float Tolerance = 0.001f;
    }

    /// <summary>Output file names and text.</summary>
    internal static class Output
    {
        internal const string PairsCsv = "pairs-thresholds.csv";
        internal const string PairsScoresCsv = "pairs-scores.csv";
        internal const string PopulatedCsv = "populated-thresholds.csv";
        internal const string PairsHeader = "threshold,duplicate_hits,duplicates,recall,false_hits,non_duplicates,false_hit_rate,precision";
        internal const string PairsScoresHeader = "qid1,qid2,is_duplicate,similarity";
        internal const string PopulatedHeader = "threshold,correct_hits,paraphrase_wrong,paraphrase_miss,paraphrases,related_wrong,related,unrelated_wrong,unrelated,precision";
        internal const string Usage = """
            Usage: dotnet run -c Release --project eval/Semdis.Eval -- [--model minilm|bge-small|gte-modernbert-base] [--pairs N] [--populated N] [--seed N] [--split dev|train] [--data file.tsv] [--out dir] [--cache dir] [--search N]
            --split train reads the training split of the same download, for a --search above the 73,000 or so different questions of the dev split. The published threshold numbers use the dev split, which is the default. With --data, the split is not used.
            """;
    }
}
