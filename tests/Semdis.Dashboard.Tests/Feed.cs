using System.Buffers;
using System.Text.Json;
using Semdis.Dashboard.Interfaces;

namespace Semdis.Dashboard.Tests;

/// <summary>A parsed feed document with short ways to reach its series.</summary>
internal sealed class Feed(JsonElement root)
{
    public JsonElement Root { get; } = root;

    public string[] Names => [.. Root.GetProperty("metrics").EnumerateArray().Select(m => m.GetProperty("name").GetString()!)];

    public static Feed Read(IMetricsCollector collector)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            collector.Write(writer);
        }

        return new Feed(JsonElement.Parse(buffer.WrittenSpan));
    }

    public JsonElement Metric(string name) => Root.GetProperty("metrics").EnumerateArray().Single(m => m.GetProperty("name").GetString() == name);

    public JsonElement[] Series(string name) => Names.Contains(name) ? [.. Metric(name).GetProperty("series").EnumerateArray()] : [];

    public double Total(string name) => Series(name).Sum(s => s.GetProperty("value").GetDouble());
}
