using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.ML.Tokenizers;
using Semdis.Eval.Constants;

namespace Semdis.Eval;

/// <summary>Turns a text into the token ids a sentence-embedding model reads: a start token, the text cut to the model's limit, an end token.</summary>
public partial class SentenceTokenizer
{
    private readonly Tokenizer _tokenizer;
    private readonly int _startId;
    private readonly int _endId;

    private SentenceTokenizer(Tokenizer tokenizer, int startId, int endId)
    {
        _tokenizer = tokenizer;
        _startId = startId;
        _endId = endId;
    }

    /// <summary>Loads an uncased BERT WordPiece vocabulary: lower case, strip accents, split CJK characters (the models' tokenizer_config.json).</summary>
    /// <param name="path">The <c>vocab.txt</c> file.</param>
    /// <returns>The tokenizer.</returns>
    public static SentenceTokenizer LoadWordPiece(string path)
    {
        var tokenizer = BertTokenizer.Create(path, new BertOptions
        {
            LowerCaseBeforeTokenization = true,
            RemoveNonSpacingMarks = true,
            IndividuallyTokenizeCjk = true,
            ApplyBasicTokenization = true,
        });
        return new SentenceTokenizer(tokenizer, tokenizer.ClassificationTokenId, tokenizer.SeparatorTokenId);
    }

    /// <summary>Loads the byte-level BPE of a ModernBERT model: NFC, the GPT-2 word split, no lower case.</summary>
    /// <param name="path">The Hugging Face <c>tokenizer.json</c> file.</param>
    /// <returns>The tokenizer.</returns>
    public static SentenceTokenizer LoadByteLevelBpe(string path)
    {
        using FileStream file = File.OpenRead(path);
        using JsonDocument json = JsonDocument.Parse(file);
        JsonElement model = json.RootElement.GetProperty(EvalConstants.TokenizerJson.Model);
        Dictionary<string, int> vocabulary = model.GetProperty(EvalConstants.TokenizerJson.Vocabulary).EnumerateObject()
            .ToDictionary(token => token.Name, token => token.Value.GetInt32(), StringComparer.Ordinal);
        Dictionary<string, int> addedTokens = json.RootElement.GetProperty(EvalConstants.TokenizerJson.AddedTokens).EnumerateArray()
            .ToDictionary(token => token.GetProperty(EvalConstants.TokenizerJson.Content).GetString()!, token => token.GetProperty(EvalConstants.TokenizerJson.Id).GetInt32(), StringComparer.Ordinal);
        var tokenizer = BpeTokenizer.Create(new BpeOptions(vocabulary)
        {
            Merges = [.. model.GetProperty(EvalConstants.TokenizerJson.Merges).EnumerateArray().Select(pair => $"{pair[0].GetString()} {pair[1].GetString()}")],
            SpecialTokens = addedTokens,
            Normalizer = new CanonicalNormalizer(),
            PreTokenizer = new RegexPreTokenizer(WordPattern(), addedTokens),
            ByteLevel = true,
        });
        return new SentenceTokenizer(tokenizer, addedTokens[EvalConstants.TokenizerJson.StartToken], addedTokens[EvalConstants.TokenizerJson.EndToken]);
    }

    /// <summary>Encodes one text.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxTokens">The most ids to return, start and end token included.</param>
    /// <returns>The ids, in the integer type ONNX models take.</returns>
    public long[] Encode(string text, int maxTokens) =>
        [_startId, .. _tokenizer.EncodeToIds(text, maxTokens - 2, out _, out _).Select(id => (long)id), _endId];

    [GeneratedRegex(EvalConstants.TokenizerJson.WordPattern, RegexOptions.CultureInvariant, EvalConstants.TokenizerJson.WordPatternTimeoutMilliseconds)]
    private static partial Regex WordPattern();

    /// <summary>Unicode normalization form C: Microsoft.ML.Tokenizers has no normalizer for it.</summary>
    private sealed class CanonicalNormalizer : Normalizer
    {
        public override string Normalize(string original) => original.Normalize(NormalizationForm.FormC);

        public override string Normalize(ReadOnlySpan<char> original) => Normalize(original.ToString());
    }
}
