using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Results;

/// <summary>
/// An immutable question, answer and embedding stored in one cache scope.
/// </summary>
/// <remarks>
/// <para>
/// Entries are created by the store that holds them. In an entry of the in-memory store the embedding is a private,
/// unit-length copy of the vector supplied when the entry was stored, so later changes to the
/// caller's buffer cannot affect the cache.
/// </para>
/// <para>
/// A store other than the in-memory one uses the public constructor, which needs no in-memory bookkeeping. Such an entry
/// has an empty <see cref="Embedding"/>, an <see cref="EstimatedBytes"/> of <c>0</c>, and the default in-memory
/// bookkeeping (<see cref="IsReferenced"/> and <see cref="IsRemoved"/> are <see langword="false"/>). Its tags are checked
/// and de-duplicated like the in-memory store's.
/// </para>
/// </remarks>
public sealed class CacheEntry
{
    private readonly float[] _embedding;
    private readonly string[] _tags;
    private readonly ReadOnlyCollection<string> _tagView;

    // Mutable bookkeeping owned by InMemoryStore. Not visible to callers.
    private StrongBox<CacheEntry?>? _trackingBox;
    private int _referenced;   // eviction hint (CLOCK second-chance bit): set on hit, cleared by the eviction policy
    internal int Removed;      // set to 1 exactly once, under the partition write lock, when unlinked

    /// <summary>Initializes a new instance of the <see cref="CacheEntry"/> class for a store that keeps its own bookkeeping, such as a database provider.</summary>
    /// <remarks>
    /// The entry carries no embedding (<see cref="Embedding"/> is empty) and an <see cref="EstimatedBytes"/> of <c>0</c>, and its
    /// eviction hint (<see cref="IsReferenced"/>) is only meaningful to the in-memory store.
    /// </remarks>
    /// <param name="id">The entry id, as the store assigned it when the entry was stored.</param>
    /// <param name="scope">The scope the entry belongs to.</param>
    /// <param name="question">The question, exactly as it was stored.</param>
    /// <param name="response">The answer.</param>
    /// <param name="tags">
    /// The entry's tags, or <see langword="null"/> for none. The list is copied, checked by the rules of
    /// <see cref="CacheEntryOptions.Validate"/>, and duplicates (compared ordinally) are dropped, keeping the first.
    /// </param>
    /// <param name="expiresAt">When the entry expires, or <see langword="null"/> if it never does.</param>
    /// <exception cref="ArgumentNullException"><paramref name="scope"/>, <paramref name="question"/> or <paramref name="response"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A tag is invalid, or there are more than <see cref="CacheEntryOptions.MaxTags"/> distinct tags.</exception>
    public CacheEntry(Guid id, CacheScope scope, string question, CachedResponse response, IReadOnlyCollection<string>? tags = null, DateTimeOffset? expiresAt = null)
        : this(
            id,
            scope ?? throw new ArgumentNullException(nameof(scope)),
            question ?? throw new ArgumentNullException(nameof(question)),
            question,
            response ?? throw new ArgumentNullException(nameof(response)),
            [],
            DistinctValidTags(tags),
            long.MaxValue,
            expiresAt,
            0)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="CacheEntry"/> class with the in-memory store's bookkeeping. For the in-memory engine only.</summary>
    /// <param name="id">The entry id.</param>
    /// <param name="scope">The scope.</param>
    /// <param name="question">The question as stored.</param>
    /// <param name="canonicalKey">The exact-match key.</param>
    /// <param name="response">The answer.</param>
    /// <param name="normalizedEmbedding">A private unit-length vector.</param>
    /// <param name="tags">The tags.</param>
    /// <param name="expiresAtTimestamp">The monotonic expiry timestamp, or <see cref="long.MaxValue"/>.</param>
    /// <param name="expiresAt">The display expiry.</param>
    /// <param name="estimatedBytes">The estimated size.</param>
    internal CacheEntry(
        Guid id,
        CacheScope scope,
        string question,
        string canonicalKey,
        CachedResponse response,
        float[] normalizedEmbedding,
        string[] tags,
        long expiresAtTimestamp,
        DateTimeOffset? expiresAt,
        long estimatedBytes)
    {
        Id = id;
        Scope = scope;
        Question = question;
        CanonicalKey = canonicalKey;
        Response = response;
        _embedding = normalizedEmbedding;
        _tags = tags;
        _tagView = tags.Length == 0 ? ReadOnlyCollection<string>.Empty : new ReadOnlyCollection<string>(tags);
        ExpiresAtTimestamp = expiresAtTimestamp;
        ExpiresAt = expiresAt;
        EstimatedBytes = estimatedBytes;
    }

    // The engine's tag rules: CacheEntryOptions.Validate, then ordinal de-duplication that keeps the first occurrence.
    private static string[] DistinctValidTags(IReadOnlyCollection<string>? tags)
    {
        if (tags is null || tags.Count == 0)
        {
            return [];
        }

        new CacheEntryOptions { Tags = tags }.Validate(nameof(tags));
        return [.. tags.Distinct(StringComparer.Ordinal)]; // Distinct yields each value at its first occurrence
    }

    /// <summary>Gets a value indicating whether a hit has marked this entry since the eviction policy last cleared the hint. Used by the in-memory store's eviction policy only.</summary>
    public bool IsReferenced => Volatile.Read(ref _referenced) != 0;

    /// <summary>Gets a value indicating whether the in-memory store has unlinked this entry. Eviction policies should skip such entries.</summary>
    public bool IsRemoved => Volatile.Read(ref Removed) != 0;

    /// <summary>Sets the eviction hint. Wait-free; writes only when the hint is not already set.</summary>
    public void MarkReferenced()
    {
        if (Volatile.Read(ref _referenced) == 0)
        {
            Volatile.Write(ref _referenced, 1);
        }
    }

    /// <summary>Clears the eviction hint.</summary>
    /// <returns><see langword="true"/> if the hint was set.</returns>
    public bool TryClearReferenced() => Interlocked.Exchange(ref _referenced, 0) != 0;

    /// <summary>Gets the unique identifier assigned to this entry when it was stored.</summary>
    public Guid Id { get; }

    /// <summary>
    /// Gets when the entry was stored, to the millisecond and by the clock of the store, or <see langword="null"/> when its <see cref="Id"/> does
    /// not say. It is read from the id: the stores of Semdis give every entry a version 7 UUID, which starts with the time.
    /// </summary>
    public DateTimeOffset? CreatedAt
    {
        get
        {
            if (Id.Version != AbstractionsConstants.EntryId.TimeOrderedVersion)
            {
                return null;
            }

            Span<byte> bytes = stackalloc byte[AbstractionsConstants.EntryId.ByteCount];
            _ = Id.TryWriteBytes(bytes, bigEndian: true, out _);
            long milliseconds = (long)(BinaryPrimitives.ReadUInt64BigEndian(bytes) >> AbstractionsConstants.EntryId.BitsAfterTime);
            return milliseconds <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds() ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds) : null;
        }
    }

    /// <summary>Gets the scope that the entry belongs to.</summary>
    public CacheScope Scope { get; }

    /// <summary>Gets the question text, exactly as it was stored.</summary>
    public string Question { get; }

    /// <summary>Gets the cached answer.</summary>
    public CachedResponse Response { get; }

    /// <summary>Gets a read-only view of the stored embedding, normalized to unit length. Empty for an entry built with the public constructor.</summary>
    public ReadOnlySpan<float> Embedding => _embedding;

    /// <summary>Gets the entry's tags, or an empty list when it has none.</summary>
    public IReadOnlyList<string> Tags => _tagView;

    /// <summary>
    /// Gets when the entry expires, or <see langword="null"/> if it never does. In the in-memory store this is for display only:
    /// expiry is decided with the cache's monotonic clock, so wall-clock changes do not affect it.
    /// </summary>
    public DateTimeOffset? ExpiresAt { get; }

    /// <summary>
    /// Gets the estimated memory this entry costs, including its share of the cache's indexes, as
    /// counted against the in-memory store's byte budget; <c>0</c> for an entry built with the public constructor.
    /// </summary>
    public long EstimatedBytes { get; }

    /// <summary>Gets the exact-match key (the canonical question for normalized modes).</summary>
    internal string CanonicalKey { get; }

    /// <summary>Gets the monotonic expiry timestamp, or <see cref="long.MaxValue"/> if the entry never expires.</summary>
    internal long ExpiresAtTimestamp { get; }

    /// <summary>Gets the stored unit-length vector without wrapping it, for the search loop.</summary>
    internal float[] Vector => _embedding;

    /// <summary>Gets the tags array without wrapping it.</summary>
    internal string[] TagArray => _tags;

    /// <summary>
    /// Gets the box the eviction queue and expiry heap hold instead of the entry. Emptying it (<see cref="ReleaseTracking"/>)
    /// frees the entry's answer and vector at once, while the empty box waits in those structures to be skipped.
    /// Created on first use, under the partition write lock that adds the entry.
    /// </summary>
    internal StrongBox<CacheEntry?> TrackingBox => _trackingBox ??= new StrongBox<CacheEntry?>(this);

    /// <summary>Empties <see cref="TrackingBox"/>. Called once, when the entry is unlinked.</summary>
    internal void ReleaseTracking() => _trackingBox?.Value = null;

    internal bool IsExpired(long now) => now >= ExpiresAtTimestamp;
}
