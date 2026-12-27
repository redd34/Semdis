namespace Semdis.Eval;

/// <summary>The file in a model's repository that holds its tokenizer.</summary>
/// <param name="Name">The path inside the repository.</param>
/// <param name="Sha256">The SHA-256 of the file at the pinned commit.</param>
/// <param name="Load">Reads the downloaded file.</param>
public sealed record TokenizerFile(string Name, string Sha256, Func<string, SentenceTokenizer> Load);
