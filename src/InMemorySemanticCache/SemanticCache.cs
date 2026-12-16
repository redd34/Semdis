using System.Diagnostics.CodeAnalysis;
using System.Numerics.Tensors;
using System.Runtime.InteropServices;

namespace InMemorySemanticCache;

/// <summary>
/// An in-memory cache that finds stored answers by exact question text or by the cosine
/// similarity of question embeddings, strictly inside an explicit <see cref="CacheScope"/>.
/// </summary>
/// <remarks>
/// <para>
/// Each scope is a separate partition. A lookup selects the partition by scope equality first and
/// only ever compares text or vectors within it.
/// </para>
/// <para>
/// Exact lookups need no embedding: call <see cref="FindExact"/> first and compute an embedding
/// only if it misses. Semantic lookups return the highest-scoring entry when its similarity is at
/// least <see cref="SimilarityThreshold"/>.
/// </para>
/// <para>
/// This type is not thread-safe. Callers that share an instance across threads must synchronize
/// access to it.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var cache = new SemanticCache(new SemanticCacheOptions { SimilarityThreshold = 0.9f });
/// cache.Store(scope, "How do I return an item?", new CachedResponse("Use the returns portal."), questionVector);
///
/// CacheLookupResult result = cache.FindExact(scope, "Can I send my purchase back?");
/// if (!result.IsHit)
/// {
///     result = cache.FindSimilar(scope, paraphraseVector);
/// }
/// </code>
/// </example>
public sealed class SemanticCache
{
    /// <summary>
    /// Scores this close to 1 are reported as exactly 1. Single-precision rounding leaves the score
    /// of an identical vector up to about 1e-6 below 1 at typical embedding sizes; without this, a
    /// threshold of 1 would miss identical vectors unpredictably.
    /// </summary>
    private const float NearIdenticalTolerance = 1e-5f;

    private readonly Dictionary<CacheScope, Partition> _partitions = [];

    /// <summary>Initializes a new instance of the <see cref="SemanticCache"/> class.</summary>
    /// <param name="options">The cache configuration. Values are copied; later changes have no effect.</param>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public SemanticCache(SemanticCacheOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        SimilarityThreshold = options.SimilarityThreshold;
    }

    /// <summary>
    /// Gets the minimum cosine similarity, inclusive, required for a semantic lookup to hit.
    /// </summary>
    public float SimilarityThreshold { get; }

    /// <summary>Gets the total number of entries across all scopes.</summary>
    public int Count { get; private set; }

    /// <summary>
    /// Stores an answer for a question in a scope, replacing any entry in the same scope with the
    /// identical question text.
    /// </summary>
    /// <param name="scope">The partition to store the entry in.</param>
    /// <param name="question">The question text. Exact lookups compare it ordinally.</param>
    /// <param name="response">The answer to store.</param>
    /// <param name="embedding">
    /// The question's embedding. It must have <see cref="CacheScope.EmbeddingDimensions"/>
    /// components, all finite and not all zero, and a sum of squares that is a normal
    /// single-precision value. The cache keeps a private,
    /// unit-length copy.
    /// </param>
    /// <returns>The new entry, with a newly assigned <see cref="CacheEntry.Id"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// <paramref name="scope"/>, <paramref name="question"/> or <paramref name="response"/> is <see langword="null"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// <paramref name="question"/> is empty, or <paramref name="embedding"/> is invalid for the scope.
    /// The cache is unchanged.
    /// </exception>
    public CacheEntry Store(CacheScope scope, string question, CachedResponse response, ReadOnlySpan<float> embedding)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(question);
        ArgumentNullException.ThrowIfNull(response);
        float[] vector = Embeddings.CreateNormalizedCopy(embedding, scope.EmbeddingDimensions, nameof(embedding));

        var entry = new CacheEntry(Guid.CreateVersion7(), scope, question, response, vector);

        ref Partition? partition = ref CollectionsMarshal.GetValueRefOrAddDefault(_partitions, scope, out _);
        partition ??= new Partition();
        if (partition.AddOrReplace(entry))
        {
            Count++;
        }

        return entry;
    }

    /// <summary>
    /// Finds the entry in a scope whose question text is identical to <paramref name="question"/>.
    /// No embedding is required.
    /// </summary>
    /// <param name="scope">The partition to search.</param>
    /// <param name="question">The question text, compared ordinally.</param>
    /// <returns>An <see cref="CacheMatchKind.Exact"/> hit with a similarity of <c>1</c>, or a miss.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> or <paramref name="question"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="question"/> is empty.</exception>
    public CacheLookupResult FindExact(CacheScope scope, string question)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrEmpty(question);

        return _partitions.TryGetValue(scope, out Partition? partition) && partition.TryGetByQuestion(question, out CacheEntry? entry)
            ? CacheLookupResult.Exact(entry)
            : CacheLookupResult.Miss;
    }

    /// <summary>
    /// Finds the entry in a scope whose embedding is most similar to <paramref name="embedding"/>,
    /// provided the cosine similarity is at least <see cref="SimilarityThreshold"/>.
    /// </summary>
    /// <param name="scope">The partition to search.</param>
    /// <param name="embedding">
    /// The query embedding, subject to the same rules as in <see cref="Store"/>. It does not need
    /// to be normalized and is not modified.
    /// </param>
    /// <returns>A <see cref="CacheMatchKind.Semantic"/> hit carrying the measured similarity, or a miss.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="embedding"/> is invalid for the scope.</exception>
    public CacheLookupResult FindSimilar(CacheScope scope, ReadOnlySpan<float> embedding)
    {
        ArgumentNullException.ThrowIfNull(scope);
        float norm = Embeddings.GetValidatedNorm(embedding, scope.EmbeddingDimensions, nameof(embedding));

        return _partitions.TryGetValue(scope, out Partition? partition)
            ? partition.FindNearest(embedding, norm, SimilarityThreshold)
            : CacheLookupResult.Miss;
    }

    /// <summary>
    /// The entries of one scope: a question index for exact lookups and a dense list for scans.
    /// </summary>
    private sealed class Partition
    {
        private readonly Dictionary<string, int> _indexByQuestion = new(StringComparer.Ordinal);
        private readonly List<CacheEntry> _entries = [];

        /// <summary>Adds the entry, or replaces the one with the same question.</summary>
        /// <returns><see langword="true"/> if the entry was added; <see langword="false"/> if it replaced another.</returns>
        public bool AddOrReplace(CacheEntry entry)
        {
            ref int index = ref CollectionsMarshal.GetValueRefOrAddDefault(_indexByQuestion, entry.Question, out bool exists);
            if (exists)
            {
                _entries[index] = entry;
                return false;
            }

            index = _entries.Count;
            _entries.Add(entry);
            return true;
        }

        public bool TryGetByQuestion(string question, [NotNullWhen(true)] out CacheEntry? entry)
        {
            if (_indexByQuestion.TryGetValue(question, out int index))
            {
                entry = _entries[index];
                return true;
            }

            entry = null;
            return false;
        }

        /// <summary>Scans every entry and returns the most similar one if it meets the threshold.</summary>
        /// <param name="query">A validated query vector, not necessarily unit length.</param>
        /// <param name="queryNorm">The Euclidean norm of <paramref name="query"/>.</param>
        /// <param name="threshold">The inclusive similarity threshold.</param>
        public CacheLookupResult FindNearest(ReadOnlySpan<float> query, float queryNorm, float threshold)
        {
            // Stored vectors are unit length, so the dot product is the cosine similarity scaled
            // by the query norm, a positive constant. Ranking by the raw dot product avoids
            // normalizing the query and keeps this loop free of allocations.
            CacheEntry? best = null;
            float bestDot = float.NegativeInfinity;
            foreach (CacheEntry entry in CollectionsMarshal.AsSpan(_entries))
            {
                float dot = TensorPrimitives.Dot(query, entry.Vector);
                if (dot > bestDot)
                {
                    bestDot = dot;
                    best = entry;
                }
            }

            if (best is null)
            {
                return CacheLookupResult.Miss;
            }

            // Rounding moves the score of an identical vector fractionally above or below 1.
            float similarity = bestDot / queryNorm;
            if (similarity >= 1f - NearIdenticalTolerance)
            {
                similarity = 1f;
            }
            else if (similarity < -1f)
            {
                similarity = -1f;
            }

            return similarity >= threshold
                ? CacheLookupResult.Semantic(best, similarity)
                : CacheLookupResult.Miss;
        }
    }
}
