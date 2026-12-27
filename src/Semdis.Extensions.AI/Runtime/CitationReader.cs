using Microsoft.Extensions.AI;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>
/// Turns the citations of one answer into sources. It gives up on the whole answer when a part cannot be kept as it is, because an answer that lost a
/// citation, or cites the wrong place, must not be cached.
/// </summary>
/// <param name="keepSources">Whether the cache saves sources. When it does not, any annotation is unsupported.</param>
internal sealed class CitationReader(bool keepSources)
{
    private readonly Dictionary<(string Id, string? Uri, string? Title, string? Passage), List<(CachedSourceSpan Span, bool IsWholeContent)>> _places = [];
    private readonly List<CachedSource> _sources = [];
    private int _end;
    private long _size;

    /// <summary>Gets a value indicating whether an annotation was seen that cannot be kept. It is only about citations: other content is not looked at.</summary>
    internal bool Unsupported { get; private set; }

    /// <summary>
    /// Whether this content only carries citations of the text around it. The OpenAI client ends a streamed message with one, because the text went out before.
    /// </summary>
    internal static bool CarriesOnlyCitations(AIContent content) =>
        content.GetType() == typeof(AIContent) && content is { RawRepresentation: null, Annotations.Count: > 0 };

    /// <summary>Reads the annotations of one content.</summary>
    /// <param name="content">The content.</param>
    /// <param name="offset">How much of the answer comes before it.</param>
    internal void Add(AIContent content, int offset)
    {
        if (content.Annotations is not { Count: > 0 } annotations || Unsupported)
        {
            return;
        }

        // Positions count from the start of the content they are on. One without text of its own cites the message.
        int? length = content is TextContent { Text.Length: > 0 } text ? text.Text.Length : null;
        if (!keepSources || !annotations.All(annotation => annotation is CitationAnnotation citation && TryAdd(citation, length is null ? 0 : offset, length)))
        {
            GiveUp();
        }
    }

    /// <summary>Drops what was collected, for an answer that will not be cached.</summary>
    internal void GiveUp()
    {
        Unsupported = true;
        _places.Clear();
        _sources.Clear();
    }

    /// <summary>Determines whether every citation can be kept, once the whole answer is known.</summary>
    /// <param name="answerLength">The length of the answer.</param>
    internal bool Fits(int answerLength) => !Unsupported && _end <= answerLength;

    /// <summary>Gets the sources once the whole answer is known, or <see langword="null"/> when a citation cannot be kept.</summary>
    /// <param name="answerLength">The length of the answer.</param>
    internal IReadOnlyList<CachedSource>? Finish(int answerLength)
    {
        if (!Fits(answerLength))
        {
            return null;
        }

        // A citation of a whole content says which part of the answer it is about, unless that is all of it.
        var whole = new CachedSourceSpan(0, answerLength);
        return [.. _sources.Select(source => source with { Citations = [.. _places[KeyOf(source)].Where(place => !place.IsWholeContent || place.Span != whole).Select(place => place.Span)] })];
    }

    private static (string Id, string? Uri, string? Title, string? Passage) KeyOf(CachedSource source) => (source.Id, source.Uri, source.Title, source.Passage);

    private bool TryAdd(CitationAnnotation citation, int offset, int? length)
    {
        string? uri = citation.Url?.OriginalString;
        string? id = string.IsNullOrWhiteSpace(citation.FileId) ? uri : citation.FileId;
        if (string.IsNullOrWhiteSpace(id))
        {
            return false;
        }

        CachedSource source;
        try
        {
            source = new CachedSource(id) { Uri = uri, Title = citation.Title, Passage = citation.Snippet };
        }
        catch (ArgumentException)
        {
            return false; // too long, or not well-formed text
        }

        if (!_places.TryGetValue(KeyOf(source), out List<(CachedSourceSpan Span, bool IsWholeContent)>? places))
        {
            places = [];
            _places.Add(KeyOf(source), places);
            _sources.Add(source);
            _size += id.Length + (uri?.Length ?? 0) + (source.Title?.Length ?? 0) + (long)(source.Passage?.Length ?? 0);
        }

        if (citation.AnnotatedRegions is not { Count: > 0 } regions)
        {
            if (length is { } all)
            {
                places.Add((new CachedSourceSpan(offset, offset + all), true));
            }

            _size++;
            return IsWithinLimits();
        }

        // Before they are read, because one citation can have any number of places.
        _size += regions.Count;
        if (!IsWithinLimits())
        {
            return false;
        }

        foreach (AnnotatedRegion region in regions)
        {
            if (region is not TextSpanAnnotatedRegion { StartIndex: { } start, EndIndex: { } end } || start < 0 || end < start || end > (length ?? int.MaxValue - offset))
            {
                return false;
            }

            places.Add((new CachedSourceSpan(offset + start, offset + end), false));
            _end = Math.Max(_end, offset + end);
        }

        return true;
    }

    // No cache saves more sources than this, and a stream could send citations for ever.
    private bool IsWithinLimits() => _sources.Count <= CacheEntryOptions.MaxSources && _size <= ChatConstants.Limits.MaxCitationChars;
}
