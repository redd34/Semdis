using System.Numerics.Tensors;
using Microsoft.Extensions.AI;
using Microsoft.ML.OnnxRuntime;
using Semdis.Eval.Constants;

namespace Semdis.Eval;

/// <summary>
/// Runs a BERT-style sentence-embedding model in process with ONNX Runtime. Each text is run on its own, so there is no
/// padding and every token counts in the pooling. The vector is pooled as the model expects and L2-normalised.
/// To measure another embedder, pass any <see cref="IEmbeddingGenerator{TInput, TEmbedding}"/> to the experiments instead.
/// </summary>
public class OnnxEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    private readonly EmbeddingModel _model;
    private readonly SentenceTokenizer _tokenizer;
    private readonly InferenceSession _session;
    private readonly EmbeddingGeneratorMetadata _metadata;

    /// <summary>Loads the model.</summary>
    /// <param name="model">The model description.</param>
    /// <param name="modelPath">The verified <c>model.onnx</c> file.</param>
    /// <param name="tokenizer">The model's tokenizer.</param>
    public OnnxEmbeddingGenerator(EmbeddingModel model, string modelPath, SentenceTokenizer tokenizer)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _tokenizer = tokenizer;
        _session = new InferenceSession(modelPath);
        _metadata = new EmbeddingGeneratorMetadata(nameof(OnnxEmbeddingGenerator), null, model.CacheModelId, model.Dimensions);
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        var result = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string value in values)
        {
            cancellationToken.ThrowIfCancellationRequested();
            result.Add(new Embedding<float>(Embed(value)));
        }

        return Task.FromResult(result);
    }

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        return serviceType == typeof(EmbeddingGeneratorMetadata) ? _metadata : null;
    }

    /// <summary>Embeds one text.</summary>
    /// <param name="text">The text.</param>
    /// <returns>The unit-length vector.</returns>
    public float[] Embed(string text)
    {
        long[] inputIds = _tokenizer.Encode(text, _model.MaxTokens);
        int count = inputIds.Length;
        long[] attentionMask = new long[count];
        Array.Fill(attentionMask, 1L);
        long[] tokenTypeIds = new long[count];
        long[] shape = [1, count];

        using OrtValue idsValue = OrtValue.CreateTensorValueFromMemory(inputIds, shape);
        using OrtValue maskValue = OrtValue.CreateTensorValueFromMemory(attentionMask, shape);
        using OrtValue typesValue = OrtValue.CreateTensorValueFromMemory(tokenTypeIds, shape);
        var inputs = new Dictionary<string, OrtValue>(StringComparer.Ordinal)
        {
            [EvalConstants.Models.InputIds] = idsValue,
            [EvalConstants.Models.AttentionMask] = maskValue,
        };
        if (_session.InputMetadata.ContainsKey(EvalConstants.Models.TokenTypeIds))
        {
            // ModernBERT models have no token types, and ONNX Runtime rejects an input the model does not name.
            inputs[EvalConstants.Models.TokenTypeIds] = typesValue;
        }

        using var runOptions = new RunOptions();
        using IDisposableReadOnlyCollection<OrtValue> outputs = _session.Run(runOptions, inputs, [EvalConstants.Models.HiddenStateOutput]);

        // last_hidden_state is [1, count, dimensions].
        ReadOnlySpan<float> hidden = outputs[0].GetTensorDataAsSpan<float>();
        int dimensions = _model.Dimensions;
        float[] vector = new float[dimensions];
        if (_model.ClsPooling)
        {
            hidden[..dimensions].CopyTo(vector);
        }
        else
        {
            for (int token = 0; token < count; token++)
            {
                TensorPrimitives.Add(vector, hidden.Slice(token * dimensions, dimensions), vector);
            }

            TensorPrimitives.Divide(vector, count, vector);
        }

        TensorPrimitives.Divide(vector, TensorPrimitives.Norm(vector), vector);
        return vector;
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the ONNX Runtime session.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing)
        {
            _session.Dispose();
        }
    }
}
