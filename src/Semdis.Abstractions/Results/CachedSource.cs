using System.Buffers;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Results;

/// <summary>
/// A document, or a passage of one, that an answer came from. Only <see cref="Id"/> is required. Which of the other parts a cache saves
/// is one of its settings.
/// </summary>
/// <remarks>Several sources of one entry may have the same id, such as two passages of one document.</remarks>
public sealed record CachedSource
{
    private static readonly JsonWriterOptions s_plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The longest <see cref="Id"/>, in characters.</summary>
    public const int MaxIdLength = AbstractionsConstants.Limits.MaxSourceIdLength;

    /// <summary>The longest <see cref="Uri"/>, in characters.</summary>
    public const int MaxUriLength = AbstractionsConstants.Limits.MaxSourceUriLength;

    /// <summary>The longest <see cref="Title"/>, in characters.</summary>
    public const int MaxTitleLength = AbstractionsConstants.Limits.MaxSourceTitleLength;

    /// <summary>The longest <see cref="Version"/>, in characters.</summary>
    public const int MaxVersionLength = AbstractionsConstants.Limits.MaxSourceVersionLength;

    /// <summary>Initializes a new instance of the <see cref="CachedSource"/> class.</summary>
    /// <param name="id">The document's id in your system, such as a file id, a database key or a link.</param>
    /// <exception cref="ArgumentNullException"><paramref name="id"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="id"/> is blank, longer than <see cref="MaxIdLength"/>, or not well-formed text.</exception>
    public CachedSource(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        Id = Checked(id, MaxIdLength, nameof(id))!;
    }

    /// <summary>Gets the document's id.</summary>
    public string Id { get; }

    /// <summary>Gets a link to the document.</summary>
    /// <exception cref="ArgumentException">The value is longer than <see cref="MaxUriLength"/> or not well-formed text.</exception>
    public string? Uri
    {
        get;
        init => field = Checked(value, MaxUriLength, nameof(Uri));
    }

    /// <summary>Gets the document's title.</summary>
    /// <exception cref="ArgumentException">The value is longer than <see cref="MaxTitleLength"/> or not well-formed text.</exception>
    public string? Title
    {
        get;
        init => field = Checked(value, MaxTitleLength, nameof(Title));
    }

    /// <summary>Gets the version of the document the answer came from, such as a revision, an ETag or a date. Compare it with the current one to see whether the answer is out of date.</summary>
    /// <exception cref="ArgumentException">The value is longer than <see cref="MaxVersionLength"/> or not well-formed text.</exception>
    public string? Version
    {
        get;
        init => field = Checked(value, MaxVersionLength, nameof(Version));
    }

    /// <summary>Gets the text of the document that was used. The cache's settings limit its length.</summary>
    /// <exception cref="ArgumentException">The value is not well-formed text.</exception>
    public string? Passage
    {
        get;
        init => field = Checked(value, int.MaxValue, nameof(Passage));
    }

    /// <summary>Gets where the answer cites the source.</summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A part starts before the answer, or ends before it starts.</exception>
    public IReadOnlyList<CachedSourceSpan> Citations
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value.All(span => span.Start >= 0 && span.End >= span.Start)
                ? [.. value]
                : throw new ArgumentException(AbstractionsConstants.Messages.SourceSpanInvalid, nameof(value));
        }
    } = [];

    /// <summary>
    /// Gets other fields of the document, such as the payload of a point in a vector database. Values may be nested. A cache saves only
    /// the fields that its settings name.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A name or a text in a value is not well formed, a value is a <see langword="default"/> <see cref="JsonElement"/>, or one is nested more than 64 levels deep.</exception>
    public IReadOnlyDictionary<string, JsonElement> Metadata
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            var copy = new Dictionary<string, JsonElement>(value.Count, StringComparer.Ordinal);
            foreach ((string name, JsonElement element) in value)
            {
                Checked(name, int.MaxValue, nameof(Metadata));
                copy.Add(name, Plain(element));
            }

            field = copy.AsReadOnly();
        }
    } = ReadOnlyDictionary<string, JsonElement>.Empty;

    /// <summary>
    /// Gets the tag that an entry carries for this source when its cache allows removal by source. It holds a hash of <see cref="Id"/>, not the id.
    /// </summary>
    public string RemovalTag => AbstractionsConstants.Sources.TagPrefix + Convert.ToHexStringLower(SHA256.HashData(Encoding.Unicode.GetBytes(Id)));

    // Written out and parsed again, so what is kept is strict JSON that is always read back: the caller's parser may have allowed comments,
    // trailing commas or more depth. The copy also does not depend on the caller's document, which may be disposed.
    private static JsonElement Plain(JsonElement element)
    {
        try
        {
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer, s_plain))
            {
                element.WriteTo(json);
            }

            using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory, new JsonDocumentOptions { MaxDepth = AbstractionsConstants.Sources.MaxMetadataDepth });
            return document.RootElement.Clone();
        }
        catch (Exception exception) when (exception is InvalidOperationException or JsonException or ArgumentException)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.SourceMetadataInvalid, AbstractionsConstants.Sources.MaxMetadataDepth), nameof(element), exception);
        }
    }

    private static string? Checked(string? value, int maxLength, string name)
    {
        if (value is null)
        {
            return null;
        }

        if (value.Length > maxLength)
        {
            throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.SourceTextTooLong, maxLength), name);
        }

        return CacheScope.IsWellFormedUtf16(value) ? value : throw new ArgumentException(AbstractionsConstants.Messages.UnpairedSurrogate, name);
    }
}
