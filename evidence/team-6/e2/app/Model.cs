using Semdis.Eval;

// The pinned model and dataset of eval/Semdis.Eval, downloaded once into the same temp folder it uses and checked by SHA-256.
public static class Model
{
    public static async Task<(OnnxEmbeddingGenerator Embedder, string[] Questions)> LoadAsync(int pairs)
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("semdis-eval/1.0");
        string root = Path.Combine(Path.GetTempPath(), "semdis-eval");
        EmbeddingModel model = EmbeddingModel.MiniLm;
        string folder = Path.Combine(root, model.Name, model.Revision);
        string onnx = await Downloads.GetVerifiedAsync(http, model.FileUrl("onnx/model.onnx"), model.ModelSha256, Path.Combine(folder, "model.onnx"), default);
        string vocab = await Downloads.GetVerifiedAsync(http, model.FileUrl("vocab.txt"), "07eced375cec144d27c900241f3e339478dec958f92fddbc551f295c992038a3", Path.Combine(folder, "vocab.txt"), default);
        string zip = await Downloads.GetVerifiedAsync(http, new Uri("https://dl.fbaipublicfiles.com/glue/data/QQP-clean.zip"), "40e7c862c04eb26ee04b67fd900e76c45c6ba8e6d8fab4f8f1f8072a1a3fbae0", Path.Combine(root, "QQP-clean.zip"), default);
        using var archive = System.IO.Compression.ZipFile.OpenRead(zip);
        using var reader = new StreamReader(archive.GetEntry("QQP/dev.tsv")!.Open());
        var all = QuestionPairs.Read(reader).ToArray();
        var random = new Random(42);
        random.Shuffle(all);
        string[] questions = all.Take(pairs).SelectMany(p => new[] { p.Question1, p.Question2 }).Distinct(StringComparer.Ordinal).ToArray();
        random.Shuffle(questions);
        return (new OnnxEmbeddingGenerator(model, onnx, vocab), questions);
    }
}
