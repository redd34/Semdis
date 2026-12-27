using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using Qdrant.Client.Grpc;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Storage.Qdrant.Constants;

namespace Semdis.Storage.Qdrant;

/// <summary>
/// Turns points of your own Qdrant collections, found by a search or read by id, into sources for a cache. It works with every store, not only with
/// <see cref="QdrantStore"/>. Read the points with their payload.
/// </summary>
/// <param name="options">Which payload fields to use, or <see langword="null"/> for the point's id and everything else as metadata.</param>
[Experimental(QdrantConstants.ExperimentalId)]
public class QdrantSourceMapper(QdrantSourceMapperOptions? options = null) : ICachedSourceMapper<ScoredPoint>, ICachedSourceMapper<RetrievedPoint>
{
    private readonly string? _id = options?.IdField;
    private readonly string? _uri = options?.UriField;
    private readonly string? _title = options?.TitleField;
    private readonly string? _version = options?.VersionField;
    private readonly string? _passage = options?.PassageField;

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">The point has no usable id, or a field that should hold text holds a list or an object.</exception>
    public virtual CachedSource Map(ScoredPoint document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Map(document.Id, document.Payload);
    }

    /// <inheritdoc/>
    /// <exception cref="ArgumentException">The point has no usable id, or a field that should hold text holds a list or an object.</exception>
    public virtual CachedSource Map(RetrievedPoint document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return Map(document.Id, document.Payload);
    }

    private CachedSource Map(PointId? point, IDictionary<string, Value> payload)
    {
        string id = (_id is null ? TextOf(point) : TextOf(payload, _id))
            ?? throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.PointWithoutId, _id ?? QdrantConstants.Messages.PointIdSubject), nameof(payload));
        return new CachedSource(id)
        {
            Uri = TextOf(payload, _uri),
            Title = TextOf(payload, _title),
            Version = TextOf(payload, _version),
            Passage = TextOf(payload, _passage),
            Metadata = payload.Where(field => !IsMapped(field.Key)).ToDictionary(field => field.Key, field => ToJson(field.Value), StringComparer.Ordinal),
        };
    }

    private bool IsMapped(string field) => new[] { _id, _uri, _title, _version, _passage }.Contains(field, StringComparer.Ordinal);

    private static string? TextOf(PointId? point) => point switch
    {
        { HasUuid: true } => point.Uuid,
        { HasNum: true } => point.Num.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };

    private static string? TextOf(IDictionary<string, Value> payload, string? field)
    {
        if (field is null || !payload.TryGetValue(field, out Value? value))
        {
            return null;
        }

        return value.KindCase switch
        {
            Value.KindOneofCase.None or Value.KindOneofCase.NullValue => null,
            Value.KindOneofCase.StringValue => value.StringValue,
            Value.KindOneofCase.IntegerValue => value.IntegerValue.ToString(CultureInfo.InvariantCulture),
            Value.KindOneofCase.DoubleValue => value.DoubleValue.ToString(CultureInfo.InvariantCulture),
            _ => throw new ArgumentException(string.Format(CultureInfo.InvariantCulture, QdrantConstants.Messages.PayloadFieldNotText, field, value.KindCase), nameof(payload)),
        };
    }

    private static JsonElement ToJson(Value value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            Write(json, value);
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory);
        return document.RootElement.Clone();
    }

    private static void Write(Utf8JsonWriter json, Value value)
    {
        switch (value.KindCase)
        {
            case Value.KindOneofCase.StringValue:
                json.WriteStringValue(value.StringValue);
                break;
            case Value.KindOneofCase.IntegerValue:
                json.WriteNumberValue(value.IntegerValue);
                break;
            case Value.KindOneofCase.DoubleValue:
                json.WriteNumberValue(value.DoubleValue);
                break;
            case Value.KindOneofCase.BoolValue:
                json.WriteBooleanValue(value.BoolValue);
                break;
            case Value.KindOneofCase.ListValue:
                json.WriteStartArray();
                foreach (Value item in value.ListValue.Values)
                {
                    Write(json, item);
                }

                json.WriteEndArray();
                break;
            case Value.KindOneofCase.StructValue:
                json.WriteStartObject();
                foreach ((string name, Value field) in value.StructValue.Fields)
                {
                    json.WritePropertyName(name);
                    Write(json, field);
                }

                json.WriteEndObject();
                break;
            default:
                json.WriteNullValue();
                break;
        }
    }
}
