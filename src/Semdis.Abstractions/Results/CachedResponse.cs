using System.Buffers;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Results;

/// <summary>
/// An immutable answer stored in the cache, with the sources it came from, if any. It can also be only a list of sources, for an
/// application that caches which documents fit a question.
/// </summary>
public sealed class CachedResponse
{
    private static readonly JsonWriterOptions s_writerOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, SkipValidation = true };
    private static readonly JsonDocumentOptions s_readerOptions = new() { MaxDepth = AbstractionsConstants.Sources.MaxDepth };

    /// <summary>Initializes a new instance of the <see cref="CachedResponse"/> class.</summary>
    /// <param name="text">The answer text to store.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public CachedResponse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
        Sources = ReadOnlyCollection<CachedSource>.Empty; // shared, so a plain answer costs no list
    }

    /// <summary>Initializes a new instance of the <see cref="CachedResponse"/> class with the sources of the answer.</summary>
    /// <param name="text">The answer text to store.</param>
    /// <param name="sources">The sources. The list is copied. A cache saves the parts of them that its settings allow, and by default none.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/>, <paramref name="sources"/> or a source is <see langword="null"/>.</exception>
    public CachedResponse(string text, IReadOnlyCollection<CachedSource> sources)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(sources);
        Text = text;
        CachedSource[] copy = [.. sources];
        if (Array.Exists(copy, source => source is null))
        {
            throw new ArgumentNullException(nameof(sources), AbstractionsConstants.Messages.SourceNull);
        }

        Sources = copy.AsReadOnly();
    }

    /// <summary>Initializes a new instance of the <see cref="CachedResponse"/> class that is only a list of sources, without an answer.</summary>
    /// <param name="sources">The sources, at least one. The list is copied.</param>
    /// <exception cref="ArgumentNullException"><paramref name="sources"/> or a source is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="sources"/> is empty.</exception>
    public CachedResponse(IReadOnlyCollection<CachedSource> sources)
        : this(string.Empty, sources)
    {
        if (Sources.Count == 0)
        {
            throw new ArgumentException(AbstractionsConstants.Messages.NoAnswerAndNoSources, nameof(sources));
        }
    }

    // Shares the list of sources, which cannot change.
    private CachedResponse(string text, IReadOnlyList<CachedSource> sources, TokenUsage? usage)
    {
        Text = text;
        Sources = sources;
        Usage = usage;
    }

    /// <summary>Gets the answer text; empty when this is only a list of sources.</summary>
    public string Text { get; }

    /// <summary>Gets the sources, in the order they were given; empty when there are none.</summary>
    public IReadOnlyList<CachedSource> Sources { get; }

    /// <summary>
    /// Gets what the provider call that made this answer cost, or <see langword="null"/> when nobody said. On a hit it is what the hit can save.
    /// Not every store keeps it: from one that does not, a hit has <see langword="null"/>.
    /// </summary>
    public TokenUsage? Usage { get; }

    /// <summary>Gets a value indicating whether there is an answer, and not only a list of sources.</summary>
    public bool HasAnswer => Text.Length > 0;

    /// <summary>Gets this response with another <see cref="Usage"/>. The text and the sources stay.</summary>
    /// <param name="usage">The tokens of the provider call, or <see langword="null"/> for none.</param>
    /// <returns>This response when it has that usage already, otherwise a new one.</returns>
    public CachedResponse WithUsage(TokenUsage? usage) => Equals(Usage, usage) ? this : new CachedResponse(Text, Sources, usage);

    /// <summary>Gets the answer with its <see cref="Usage"/> but without the sources, for a store or cache that keeps no sources.</summary>
    /// <returns>This response when it has no sources, otherwise a new one.</returns>
    /// <exception cref="CacheEntryRefusedException">There is no answer, only a list of sources.</exception>
    public CachedResponse WithoutSources()
    {
        if (Sources.Count == 0)
        {
            return this;
        }

        return HasAnswer ? new CachedResponse(Text).WithUsage(Usage) : throw new CacheEntryRefusedException(AbstractionsConstants.Messages.SourcesNotKept);
    }

    /// <summary>
    /// Writes the sources as one text for a store to keep beside the answer. Treat it as opaque and read it back with <see cref="TryRestore"/>.
    /// </summary>
    /// <returns>The text, or <see langword="null"/> when there are no sources.</returns>
    public string? SerializeSources()
    {
        if (Sources.Count == 0)
        {
            return null;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer, s_writerOptions))
        {
            json.WriteStartObject();
            json.WriteNumber(AbstractionsConstants.Sources.FormatProperty, AbstractionsConstants.Sources.Format);
            json.WriteStartArray(AbstractionsConstants.Sources.ListProperty);
            foreach (CachedSource source in Sources)
            {
                Write(json, source);
            }

            json.WriteEndArray();
            json.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>
    /// Rebuilds a response from what a store kept. When this returns <see langword="false"/> the store must report a miss: the answer has sources
    /// that this version cannot read, and an answer must not be returned without them.
    /// </summary>
    /// <param name="text">The answer text.</param>
    /// <param name="serializedSources">What <see cref="SerializeSources"/> returned.</param>
    /// <param name="response">The response, when this returns <see langword="true"/>.</param>
    /// <returns><see langword="true"/> when the response was rebuilt.</returns>
    public static bool TryRestore(string text, string? serializedSources, [NotNullWhen(true)] out CachedResponse? response)
    {
        if (serializedSources is null)
        {
            response = new CachedResponse(text);
            return true;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(serializedSources, s_readerOptions);
            JsonElement root = document.RootElement;
            response = root.GetProperty(AbstractionsConstants.Sources.FormatProperty).GetInt32() == AbstractionsConstants.Sources.Format
                && root.GetProperty(AbstractionsConstants.Sources.ListProperty).GetArrayLength() > 0
                ? new CachedResponse(text, [.. root.GetProperty(AbstractionsConstants.Sources.ListProperty).EnumerateArray().Select(Read)])
                : null;
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            response = null;
        }

        return response is not null;
    }

    private static void Write(Utf8JsonWriter json, CachedSource source)
    {
        json.WriteStartObject();
        json.WriteString(AbstractionsConstants.Sources.IdProperty, source.Id);
        WriteOptional(json, AbstractionsConstants.Sources.UriProperty, source.Uri);
        WriteOptional(json, AbstractionsConstants.Sources.TitleProperty, source.Title);
        WriteOptional(json, AbstractionsConstants.Sources.VersionProperty, source.Version);
        WriteOptional(json, AbstractionsConstants.Sources.PassageProperty, source.Passage);
        if (source.Citations.Count > 0)
        {
            // Start, end, start, end and so on.
            json.WriteStartArray(AbstractionsConstants.Sources.CitationsProperty);
            foreach (CachedSourceSpan span in source.Citations)
            {
                json.WriteNumberValue(span.Start);
                json.WriteNumberValue(span.End);
            }

            json.WriteEndArray();
        }

        if (source.Metadata.Count > 0)
        {
            json.WriteStartObject(AbstractionsConstants.Sources.MetadataProperty);
            foreach ((string name, JsonElement value) in source.Metadata)
            {
                // The raw text keeps a number exactly as it was, whatever its precision.
                json.WritePropertyName(name);
                json.WriteRawValue(value.GetRawText(), skipInputValidation: true);
            }

            json.WriteEndObject();
        }

        json.WriteEndObject();
    }

    private static void WriteOptional(Utf8JsonWriter json, string name, string? value)
    {
        if (value is not null)
        {
            json.WriteString(name, value);
        }
    }

    private static CachedSource Read(JsonElement json) => new(json.GetProperty(AbstractionsConstants.Sources.IdProperty).GetString()!)
    {
        Uri = ReadOptional(json, AbstractionsConstants.Sources.UriProperty),
        Title = ReadOptional(json, AbstractionsConstants.Sources.TitleProperty),
        Version = ReadOptional(json, AbstractionsConstants.Sources.VersionProperty),
        Passage = ReadOptional(json, AbstractionsConstants.Sources.PassageProperty),
        Citations = json.TryGetProperty(AbstractionsConstants.Sources.CitationsProperty, out JsonElement spans)
            ? [.. spans.EnumerateArray().Select(position => position.GetInt32()).Chunk(2).Select(SpanOf)]
            : [],
        Metadata = json.TryGetProperty(AbstractionsConstants.Sources.MetadataProperty, out JsonElement metadata)
            ? metadata.EnumerateObject().ToDictionary(property => property.Name, property => property.Value, StringComparer.Ordinal)
            : new Dictionary<string, JsonElement>(StringComparer.Ordinal),
    };

    private static CachedSourceSpan SpanOf(int[] pair) => pair.Length == 2 ? new CachedSourceSpan(pair[0], pair[1]) : throw new FormatException();

    private static string? ReadOptional(JsonElement json, string name) => json.TryGetProperty(name, out JsonElement value) ? value.GetString() : null;
}
