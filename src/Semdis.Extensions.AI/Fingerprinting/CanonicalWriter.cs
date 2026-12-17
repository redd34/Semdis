using System.Buffers;
using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Fingerprinting;

/// <summary>The binary canonical stream behind the fingerprint. Every field is <c>[tag, 0x00][presence][value]</c> so nothing can shift into a neighbour.</summary>
public class CanonicalWriter : ICanonicalWriter
{
    private static readonly UTF8Encoding s_strict = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private readonly ArrayBufferWriter<byte> _buffer;
    private readonly State _state;
    private readonly string? _prefix;
    private readonly HashSet<string>? _tags;

    /// <summary>Initializes a new instance of the <see cref="CanonicalWriter"/> class.</summary>
    public CanonicalWriter()
    {
        _buffer = new ArrayBufferWriter<byte>(ChatConstants.Fingerprint.Canonical.InitialBufferBytes);
        _state = new State();
    }

    private CanonicalWriter(CanonicalWriter parent, string prefix)
    {
        _buffer = parent._buffer;
        _state = parent._state;
        _prefix = prefix;
        _tags = new HashSet<string>(StringComparer.Ordinal);
    }

    /// <inheritdoc/>
    public bool Unavailable
    {
        get => _state.Unavailable;
        private set => _state.Unavailable = value;
    }

    /// <inheritdoc/>
    public void MarkUnavailable() => Unavailable = true;

    /// <inheritdoc/>
    public ICanonicalWriter ForContributor(string name) => new CanonicalWriter(this, ChatConstants.Fingerprint.Canonical.ContributorPrefix + name + ChatConstants.Fingerprint.Canonical.ContributorSeparator);

    /// <inheritdoc/>
    public void WriteRaw(ReadOnlySpan<byte> bytes) => _buffer.Write(bytes);

    /// <inheritdoc/>
    public void WriteString(string tag, string? value)
    {
        Tag(tag, value is not null);
        if (value is null)
        {
            return;
        }

        int count;
        try
        {
            count = s_strict.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            Unavailable = true;
            WriteInt32(0);
            return;
        }

        WriteInt32(count);
        Span<byte> span = _buffer.GetSpan(count);
        s_strict.GetBytes(value, span);
        _buffer.Advance(count);
    }

    /// <inheritdoc/>
    public void WriteInt64(string tag, long? value)
    {
        Tag(tag, value.HasValue);
        if (value is { } v)
        {
            Span<byte> span = _buffer.GetSpan(ChatConstants.Fingerprint.Canonical.Int64Bytes);
            BinaryPrimitives.WriteInt64LittleEndian(span, v);
            _buffer.Advance(ChatConstants.Fingerprint.Canonical.Int64Bytes);
        }
    }

    /// <inheritdoc/>
    public void WriteBool(string tag, bool? value)
    {
        Tag(tag, value.HasValue);
        if (value is { } v)
        {
            Span<byte> span = _buffer.GetSpan(ChatConstants.Fingerprint.Canonical.BoolBytes);
            span[0] = v ? (byte)1 : (byte)0;
            _buffer.Advance(ChatConstants.Fingerprint.Canonical.BoolBytes);
        }
    }

    /// <inheritdoc/>
    public void WriteDouble(string tag, double? value)
    {
        Tag(tag, value.HasValue);
        if (value is { } v)
        {
            if (double.IsNaN(v) || double.IsInfinity(v))
            {
                Unavailable = true;
                v = 0d;
            }

            if (v == 0d)
            {
                v = 0d; // rewrites -0.0 to +0.0
            }

            Span<byte> span = _buffer.GetSpan(ChatConstants.Fingerprint.Canonical.Int64Bytes);
            BinaryPrimitives.WriteInt64LittleEndian(span, BitConverter.DoubleToInt64Bits(v));
            _buffer.Advance(ChatConstants.Fingerprint.Canonical.Int64Bytes);
        }
    }

    /// <inheritdoc/>
    public void WriteStringList(string tag, IReadOnlyList<string>? values)
    {
        Tag(tag, values is not null);
        if (values is null)
        {
            return;
        }

        WriteInt32(values.Count);
        foreach (string item in values)
        {
            WriteLengthPrefixed(item);
        }
    }

    /// <inheritdoc/>
    public void WriteJson(string tag, JsonElement? value)
    {
        Tag(tag, value.HasValue);
        if (value is not { } element)
        {
            return;
        }

        var json = new ArrayBufferWriter<byte>(ChatConstants.Fingerprint.Canonical.JsonBufferBytes);
        using (var writer = new Utf8JsonWriter(json))
        {
            WriteCanonical(writer, element);
        }

        WriteInt32(json.WrittenCount);
        _buffer.Write(json.WrittenSpan);
    }

    /// <inheritdoc/>
    public string Hash() => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(_buffer.WrittenSpan));

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (JsonProperty property in element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    WriteCanonical(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;
            case JsonValueKind.String:
                writer.WriteStringValue(element.GetString());
                break;
            case JsonValueKind.Number:
                writer.WriteRawValue(element.GetRawText());
                break;
            case JsonValueKind.True:
                writer.WriteBooleanValue(true);
                break;
            case JsonValueKind.False:
                writer.WriteBooleanValue(false);
                break;
            default:
                writer.WriteNullValue();
                break;
        }
    }

    private void Tag(string tag, bool present)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException(ChatConstants.Messages.TagContainsNul, nameof(tag));
        }

        if (_tags is not null && !_tags.Add(tag))
        {
            throw new InvalidOperationException($"Fingerprint tag '{tag}' was written twice by one contributor.");
        }

        string full = _prefix is null ? tag : _prefix + tag;
        int count = Encoding.UTF8.GetByteCount(full);
        Span<byte> span = _buffer.GetSpan(count + ChatConstants.Fingerprint.Canonical.TagTerminatorBytes);
        Encoding.UTF8.GetBytes(full, span);
        span[count] = 0;
        span[count + 1] = present ? (byte)1 : (byte)0;
        _buffer.Advance(count + ChatConstants.Fingerprint.Canonical.TagTerminatorBytes);
    }

    private void WriteInt32(int value)
    {
        Span<byte> span = _buffer.GetSpan(ChatConstants.Fingerprint.Canonical.Int32Bytes);
        BinaryPrimitives.WriteInt32LittleEndian(span, value);
        _buffer.Advance(ChatConstants.Fingerprint.Canonical.Int32Bytes);
    }

    private void WriteLengthPrefixed(string value)
    {
        int count;
        try
        {
            count = s_strict.GetByteCount(value);
        }
        catch (EncoderFallbackException)
        {
            Unavailable = true;
            WriteInt32(0);
            return;
        }

        WriteInt32(count);
        Span<byte> span = _buffer.GetSpan(count);
        s_strict.GetBytes(value, span);
        _buffer.Advance(count);
    }

    private sealed class State
    {
        public bool Unavailable { get; set; }
    }
}
