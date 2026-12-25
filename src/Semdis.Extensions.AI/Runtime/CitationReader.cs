using Microsoft.Extensions.AI;
using Semdis.Abstractions.Results;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>
/// Turns the citations of one answer into sources. It gives up on the whole answer when a part cannot be kept as it is, because an answer that lost a
/// citation, or cites the wrong place, must not be cached.
/// </summary>
/// <param name="keepSources">Whether the cache saves sources. When it does not, any annotation is unsupported.</param>
internal sealed class CitationReader(bool keepSources)
{
    private readonly Dictionary<(string Id, string? Uri, string? Title, string? Passage), List<CachedSourceSpan>> _spans = [];
    private readonly List<CachedSource> _sources = [];
    private int _end;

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
        Unsupported = !keepSources || !annotations.All(annotation => annotation is CitationAnnotation citation && TryAdd(citation, length is null ? 0 : offset, length));
    }

    /// <summary>Gets the sources once the whole answer is known, or <see langword="null"/> when a citation cannot be kept.</summary>
    /// <param name="answerLength">The length of the answer.</param>
    internal IReadOnlyList<CachedSource>? Finish(int answerLength)
    {
        Unsupported |= _end > answerLength;
        return Unsupported ? null : [.. _sources.Select(source => source with { Citations = _spans[KeyOf(source)] })];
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

        if (!_spans.TryGetValue(KeyOf(source), out List<CachedSourceSpan>? spans))
        {
            spans = [];
            _spans.Add(KeyOf(source), spans);
            _sources.Add(source);
        }

        foreach (AnnotatedRegion region in citation.AnnotatedRegions ?? [])
        {
            if (region is not TextSpanAnnotatedRegion { StartIndex: { } start, EndIndex: { } end } || start < 0 || end < start || end > (length ?? int.MaxValue - offset))
            {
                return false;
            }

            var span = new CachedSourceSpan(offset + start, offset + end);
            _end = Math.Max(_end, span.End);
            spans.Add(span);
        }

        return true;
    }
}
