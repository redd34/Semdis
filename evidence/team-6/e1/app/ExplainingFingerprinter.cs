using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Semdis.Abstractions.Embeddings;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Fingerprinting;
using Semdis.Extensions.AI.Interfaces;

// The default fingerprinter, unchanged, plus a count of how many different values each request field has had.
// Only field names and 64-bit hashes of values are kept: no text.
public sealed class ExplainingFingerprinter : Sha256ChatRequestFingerprinter
{
    private const int MaxValuesPerField = 1_000;
    private static readonly Meter s_meter = new("Semdis");
    private static readonly Counter<long> s_newValues = s_meter.CreateCounter<long>(
        "semdis.chat.context.new_values", "{value}", "Request fields seen with a value not seen before. Each one starts a new cache scope.");
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<long, byte>> _fields = new(StringComparer.Ordinal);
    private long _requests;

    public long Requests => Interlocked.Read(ref _requests);

    public IEnumerable<(string Field, int Distinct)> Report() =>
        _fields.Select(f => (f.Key, f.Value.Count)).Where(f => f.Count > 1).OrderByDescending(f => f.Count).ThenBy(f => f.Key);

    protected override void WriteRequest(ICanonicalWriter writer, ChatRequestView request, EmbedderIdentity embedder)
    {
        Interlocked.Increment(ref _requests);
        base.WriteRequest(new Recorder(writer, Seen), request, embedder);
    }

    private void Seen(string field, string? value)
    {
        long hash = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes(value ?? "\0null")));
        ConcurrentDictionary<long, byte> values = _fields.GetOrAdd(field, static _ => new());
        bool first = values.IsEmpty;
        if (values.Count < MaxValuesPerField && values.TryAdd(hash, 0) && !first)
        {
            s_newValues.Add(1, new KeyValuePair<string, object?>("semdis.field", field));
        }
    }

    private sealed class Recorder(ICanonicalWriter inner, Action<string, string?> seen) : ICanonicalWriter
    {
        public bool Unavailable => inner.Unavailable;
        public void MarkUnavailable() => inner.MarkUnavailable();
        public ICanonicalWriter ForContributor(string name) => inner.ForContributor(name);
        public void WriteRaw(ReadOnlySpan<byte> bytes) => inner.WriteRaw(bytes);
        public string Hash() => inner.Hash();
        public void WriteString(string tag, string? value) { seen(tag, value); inner.WriteString(tag, value); }
        public void WriteInt64(string tag, long? value) { seen(tag, value?.ToString()); inner.WriteInt64(tag, value); }
        public void WriteBool(string tag, bool? value) { seen(tag, value?.ToString()); inner.WriteBool(tag, value); }
        public void WriteDouble(string tag, double? value) { seen(tag, value?.ToString("R")); inner.WriteDouble(tag, value); }
        public void WriteStringList(string tag, IReadOnlyList<string>? values) { seen(tag, values is null ? null : JsonSerializer.Serialize(values)); inner.WriteStringList(tag, values); }
        public void WriteJson(string tag, JsonElement? value) { seen(tag, value?.GetRawText()); inner.WriteJson(tag, value); }
    }
}
