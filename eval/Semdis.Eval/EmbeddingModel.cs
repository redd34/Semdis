using System.Globalization;
using Semdis.Eval.Constants;

namespace Semdis.Eval;

/// <summary>A built-in sentence-embedding model: where its files come from and how its token vectors become one vector.</summary>
/// <param name="Name">The short name used on the command line.</param>
/// <param name="Id">The Hugging Face repository id.</param>
/// <param name="Revision">The pinned repository commit.</param>
/// <param name="ModelSha256">The SHA-256 of <c>onnx/model.onnx</c> at that commit.</param>
/// <param name="MaxTokens">The most word pieces the model reads, special tokens included. Longer input is cut.</param>
/// <param name="ClsPooling"><see langword="true"/> to use the first ([CLS]) token's vector; <see langword="false"/> for the mean of all tokens.</param>
public sealed record EmbeddingModel(string Name, string Id, string Revision, string ModelSha256, int MaxTokens, bool ClsPooling)
{
    /// <summary>all-MiniLM-L6-v2: mean pooling, then L2 normalisation (its sentence-transformers pooling config).</summary>
    public static EmbeddingModel MiniLm { get; } = new(
        EvalConstants.Models.MiniLmName, EvalConstants.Models.MiniLmId, EvalConstants.Models.MiniLmRevision, EvalConstants.Models.MiniLmModelSha256, EvalConstants.Models.MiniLmMaxTokens, ClsPooling: false);

    /// <summary>bge-small-en-v1.5: [CLS] pooling, then L2 normalisation (its sentence-transformers pooling config).</summary>
    public static EmbeddingModel BgeSmall { get; } = new(
        EvalConstants.Models.BgeName, EvalConstants.Models.BgeId, EvalConstants.Models.BgeRevision, EvalConstants.Models.BgeModelSha256, EvalConstants.Models.BgeMaxTokens, ClsPooling: true);

    /// <summary>Gets the model id the cache records with every entry: repository and revision.</summary>
    public string CacheModelId => Id + "@" + Revision;

    /// <summary>Gets the download address of a file in the model's repository at the pinned revision.</summary>
    /// <param name="file">The path inside the repository.</param>
    /// <returns>The address.</returns>
    public Uri FileUrl(string file) => new(string.Format(CultureInfo.InvariantCulture, EvalConstants.Models.s_urlFormat, Id, Revision, file));
}
