using System.Text;
using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;

// Sketch of a Semdis.Tuning package: record real traffic through the store seam, replay it at other thresholds. Public API only.

/// <summary>Appends every looked-up question to a file. Every request starts with an exact lookup, so this sees all of them, once each.</summary>
public sealed class RecordTrafficDecorator(TextWriter file) : ISemdisStoreDecorator
{
    public ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store) => new Recorder(store, file);

    private sealed class Recorder(ISemdisStore inner, TextWriter file) : ISemdisStore
    {
        public float SimilarityThreshold => inner.SimilarityThreshold;

        public ValueTask<CacheLookupResult> FindExactAsync(CacheScope scope, string question, CancellationToken ct = default)
        {
            lock (file) file.Write($"{scope.Fingerprint}\t{Clean(question)}\n");
            return inner.FindExactAsync(scope, question, ct);
        }

        public ValueTask<CacheLookupResult> FindSimilarAsync(CacheScope s, ReadOnlyMemory<float> e, float? t = null, CancellationToken ct = default) => inner.FindSimilarAsync(s, e, t, ct);
        public ValueTask<StoreStats> GetStatsAsync(CancellationToken ct = default) => inner.GetStatsAsync(ct);
        public ValueTask<CacheEntry> StoreAsync(CacheScope s, string q, CachedResponse r, ReadOnlyMemory<float> e, CacheEntryOptions? o = null, CancellationToken ct = default) => inner.StoreAsync(s, q, r, e, o, ct);
        public ValueTask<StoreResult> TryStoreAsync(CacheScope s, string q, CachedResponse r, ReadOnlyMemory<float> e, CacheEntryOptions? o = null, CancellationToken ct = default) => inner.TryStoreAsync(s, q, r, e, o, ct);
        public ValueTask<long> GetScopeVersionAsync(CacheScope s, CancellationToken ct = default) => inner.GetScopeVersionAsync(s, ct);
        public ValueTask<bool> RemoveAsync(CacheScope s, Guid id, CancellationToken ct = default) => inner.RemoveAsync(s, id, ct);
        public ValueTask<int> RemoveScopeAsync(CacheScope s, CancellationToken ct = default) => inner.RemoveScopeAsync(s, ct);
        public ValueTask<int> RemoveByTagAsync(CacheScope s, string tag, CancellationToken ct = default) => inner.RemoveByTagAsync(s, tag, ct);
        public ValueTask<int> CompactAsync(CancellationToken ct = default) => inner.CompactAsync(ct);
    }

    public static string Clean(string text) => text.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
}

public sealed record SemanticHit(string Cached, string Asked, float Similarity);

public sealed record ReplayResult(float Threshold, int Requests, int ExactHits, IReadOnlyList<SemanticHit> SemanticHits)
{
    public int Hits => ExactHits + SemanticHits.Count;
}

public static class Replay
{
    /// <summary>Runs a recorded trace, in order, through an empty cache at one threshold, storing after every miss as GetOrCreateAsync does.</summary>
    public static async Task<ReplayResult> RunAsync(IEnumerable<string> trace, IEmbeddingGenerator<string, Embedding<float>> embedder, float threshold)
    {
        ISemdisCache cache = SemdisCache.Create(embedder, threshold);
        var hits = new List<SemanticHit>();
        int requests = 0, exact = 0;
        foreach (string line in trace)
        {
            string[] field = line.Split('\t', 2);
            ISemdisScopedCache scoped = cache.ForScope(new SemdisScope { TenantId = "replay", AuthorizationScope = "replay", KnowledgeRevision = "replay", RequestContext = field[0] });
            requests++;
            CacheLookupResult found = await scoped.GetAsync(field[1]);
            if (!found.IsHit) await scoped.SetAsync(field[1], new CachedResponse("replayed"));
            else if (found.MatchKind == CacheMatchKind.Exact) exact++;
            else hits.Add(new SemanticHit(found.Entry.Question, field[1], found.Similarity));
        }

        return new ReplayResult(threshold, requests, exact, hits);
    }

    /// <summary>The pairs a person has to judge, in the format <c>eval/Semdis.Eval --data</c> already reads.</summary>
    public static string ToLabel(IEnumerable<ReplayResult> results, Func<SemanticHit, string> label)
    {
        var text = new StringBuilder("question1\tquestion2\tis_duplicate\tsimilarity\n");
        foreach (SemanticHit hit in results.SelectMany(r => r.SemanticHits).DistinctBy(h => (h.Cached, h.Asked)).OrderBy(h => h.Similarity))
        {
            text.Append(RecordTrafficDecorator.Clean(hit.Cached)).Append('\t').Append(RecordTrafficDecorator.Clean(hit.Asked)).Append('\t')
                .Append(label(hit)).Append('\t').Append(hit.Similarity.ToString("F4", System.Globalization.CultureInfo.InvariantCulture)).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The top of the 95% Wilson interval for wrong/total: how bad it may really be, given this many labels.</summary>
    public static double WrongAtMost(int wrong, int total)
    {
        if (total == 0) return 1;
        const double z = 1.96;
        double p = (double)wrong / total, z2n = z * z / total;
        return (p + (z2n / 2) + (z * Math.Sqrt((p * (1 - p) / total) + (z2n / (4 * total))))) / (1 + z2n);
    }
}
