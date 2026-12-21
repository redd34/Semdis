using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

internal static class CoverageHelpers
{
    public static readonly SemdisScope Scope = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "role:customer",
        KnowledgeRevision = "kb-1",
        RequestContext = "faq:v1",
    };

    public static ServiceProvider Build(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        register(services);
        return services.BuildServiceProvider(validateScopes: true);
    }
}

/// <summary>A hand-advanced clock; the Semdis.Tests project does not reference the testing package.</summary>
internal sealed class CoverageTimeProvider : TimeProvider
{
    private DateTimeOffset _utcNow = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private long _timestamp = 1_000;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public override long GetTimestamp() => _timestamp;

    public void Advance(TimeSpan by)
    {
        _utcNow += by;
        _timestamp += by.Ticks;
    }
}

/// <summary>An embedder that produces the fake generator's vectors and lets a test run code in the middle of EmbedAsync.</summary>
internal sealed class CoverageCallbackEmbedder(string modelId = "callback-8d") : IEmbedder
{
    public Func<CancellationToken, ValueTask>? OnEmbed { get; set; }

    public int Calls { get; private set; }

    public EmbedderIdentity Identity { get; } = new(modelId, 8);

    public async ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default)
    {
        Calls++;
        using var generator = new FakeEmbeddingGenerator();
        GeneratedEmbeddings<Embedding<float>> result = await generator.GenerateAsync([text], cancellationToken: cancellationToken);
        if (OnEmbed is { } hook)
        {
            await hook(cancellationToken);
        }

        return result[0].Vector;
    }
}

internal sealed class CoverageCountingNormalizer : IQuestionNormalizer
{
    private readonly UnicodeQuestionNormalizer _inner = new(ignoreCase: true);

    public int Calls { get; private set; }

    public StringComparer KeyComparer => _inner.KeyComparer;

    public bool IsCanonical(ReadOnlySpan<char> text)
    {
        Calls++;
        return _inner.IsCanonical(text);
    }

    public string Canonicalize(string text)
    {
        Calls++;
        return _inner.Canonicalize(text);
    }

    public int CanonicalizeInto(ReadOnlySpan<char> text, Span<char> destination)
    {
        Calls++;
        return _inner.CanonicalizeInto(text, destination);
    }

    public string GetStorageKey(string question)
    {
        Calls++;
        return _inner.GetStorageKey(question);
    }
}

internal sealed class CoverageCountingGuard : IMatchGuard
{
    public int Calls { get; private set; }

    public bool Reject { get; set; }

    public bool Accept(in MatchCandidate candidate)
    {
        Calls++;
        return !Reject;
    }
}

internal sealed class CoverageCountingSizeEstimator : ISizeEstimator
{
    private readonly DefaultSizeEstimator _inner = new();

    public int Calls { get; private set; }

    public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry)
    {
        Calls++;
        return _inner.Estimate(question, canonicalKey, response, dimensions, tags, hasExpiry);
    }
}

internal sealed class CoverageCountingIndexFactory : IVectorIndexFactory
{
    private readonly FlatVectorIndexFactory _inner = new();

    public int Scans { get; private set; }

    public int Adds { get; private set; }

    public IVectorIndex Create(int dimensions) => new CountingIndex(_inner.Create(dimensions), this);

    private sealed class CountingIndex(IVectorIndex inner, CoverageCountingIndexFactory owner) : IVectorIndex
    {
        public int Dimensions => inner.Dimensions;

        public int Count => inner.Count;

        public int Add(float[] unitVector)
        {
            owner.Adds++;
            return inner.Add(unitVector);
        }

        public void Replace(int slot, float[] unitVector) => inner.Replace(slot, unitVector);

        public int RemoveAt(int slot) => inner.RemoveAt(slot);

        public void Clear() => inner.Clear();

        public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
        {
            owner.Scans++;
            return inner.TryFindBest(query, queryNorm, minScore, expiresAtTimestamps, now, out best);
        }
    }
}
