using System.Globalization;
using System.Text.Json;
using Semdis.Dashboard.Constants;

namespace Semdis.Dashboard.Collection;

/// <summary>The current value of one combination of tags. Holds text and numbers only, never an object that was passed as a tag value.</summary>
internal sealed class MetricSeries
{
    private readonly KeyValuePair<string, string>[] _tags;
    private readonly double[]? _bounds;
    private readonly long[]? _counts;
    private long _bits; // the value as a double, or the sum for a histogram

    /// <summary>Initializes a new instance of the <see cref="MetricSeries"/> class.</summary>
    /// <param name="tags">The tags; copied.</param>
    /// <param name="bounds">The bucket boundaries of a histogram, or <see langword="null"/>.</param>
    /// <param name="next">Another series with the same hash.</param>
    public MetricSeries(ReadOnlySpan<KeyValuePair<string, object?>> tags, double[]? bounds, MetricSeries? next)
    {
        _tags = new KeyValuePair<string, string>[tags.Length];
        for (int i = 0; i < tags.Length; i++)
        {
            _tags[i] = new KeyValuePair<string, string>(tags[i].Key, Text(tags[i].Value));
        }

        _bounds = bounds;
        _counts = bounds is null ? null : new long[bounds.Length + 1];
        Next = next;
    }

    /// <summary>Gets another series with the same hash, or <see langword="null"/>.</summary>
    public MetricSeries? Next { get; }

    /// <summary>Gets a hash of the tags that does not depend on their order. Values are enough: an instrument's keys hardly vary.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>The hash.</returns>
    public static int Hash(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        int hash = tags.Length;
        foreach (ref readonly KeyValuePair<string, object?> tag in tags)
        {
            hash = unchecked(hash + Text(tag.Value).GetHashCode(StringComparison.Ordinal));
        }

        return hash;
    }

    /// <summary>Gets a hash of keys and values, to tell dropped series apart. Slower than <see cref="Hash"/>, and only needed when a series is new.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns>The hash. It does not depend on the order of the tags.</returns>
    public static int Identity(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        int hash = tags.Length;
        foreach (ref readonly KeyValuePair<string, object?> tag in tags)
        {
            hash = unchecked(hash + HashCode.Combine(tag.Key, Text(tag.Value)));
        }

        return hash;
    }

    /// <summary>Returns whether this series has exactly these tags, in any order.</summary>
    /// <param name="tags">The tags.</param>
    /// <returns><see langword="true"/> when they match.</returns>
    public bool Matches(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        if (tags.Length != _tags.Length)
        {
            return false;
        }

        for (int i = 0; i < tags.Length; i++)
        {
            // The same call site always passes its tags in the same order, so the first comparison nearly always decides.
            if (!IsSame(_tags[i], tags[i]) && !HasTag(tags[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Adds to a counter.</summary>
    /// <param name="value">The amount.</param>
    public void Add(double value)
    {
        long seen = Volatile.Read(ref _bits);
        while (true)
        {
            long before = Interlocked.CompareExchange(ref _bits, BitConverter.DoubleToInt64Bits(BitConverter.Int64BitsToDouble(seen) + value), seen);
            if (before == seen)
            {
                return;
            }

            seen = before;
        }
    }

    /// <summary>Sets a gauge, or a counter that reports its own total.</summary>
    /// <param name="value">The value.</param>
    public void Set(double value) => Volatile.Write(ref _bits, BitConverter.DoubleToInt64Bits(value));

    /// <summary>Puts a value into its histogram bucket.</summary>
    /// <param name="value">The value.</param>
    public void Observe(double value)
    {
        int bucket = Array.BinarySearch(_bounds!, value); // a value equal to a boundary belongs to the bucket that ends there
        Interlocked.Increment(ref _counts![bucket < 0 ? ~bucket : bucket]);
        Add(value);
    }

    /// <summary>Writes the series as one JSON object.</summary>
    /// <param name="writer">Where to write.</param>
    public void Write(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        writer.WriteStartObject(DashboardConstants.Feed.Tags);
        foreach ((string key, string value) in _tags)
        {
            writer.WriteString(key, value);
        }

        writer.WriteEndObject();
        double current = BitConverter.Int64BitsToDouble(Volatile.Read(ref _bits));
        current = double.IsFinite(current) ? current : 0; // JSON has no infinity, which adding very large values can reach
        if (_counts is null)
        {
            writer.WriteNumber(DashboardConstants.Feed.Value, current);
        }
        else
        {
            WriteHistogram(writer, current);
        }

        writer.WriteEndObject();
    }

    private static string Text(object? value) => value switch
    {
        string text => text,
        null => string.Empty,
        bool flag => flag ? DashboardConstants.Feed.True : DashboardConstants.Feed.False,
        IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static bool IsSame(KeyValuePair<string, string> own, KeyValuePair<string, object?> other) =>
        string.Equals(own.Key, other.Key, StringComparison.Ordinal) && string.Equals(own.Value, Text(other.Value), StringComparison.Ordinal);

    private bool HasTag(KeyValuePair<string, object?> tag) => Array.Exists(_tags, own => IsSame(own, tag));

    private void WriteHistogram(Utf8JsonWriter writer, double sum)
    {
        // The total is added up from the buckets that are written, so the two agree even while values keep arriving.
        long[] counts = new long[_counts!.Length];
        long total = 0;
        for (int i = 0; i < counts.Length; i++)
        {
            counts[i] = Volatile.Read(ref _counts[i]);
            total += counts[i];
        }

        writer.WriteNumber(DashboardConstants.Feed.Count, total);
        writer.WriteNumber(DashboardConstants.Feed.Sum, sum);
        writer.WriteStartArray(DashboardConstants.Feed.Bounds);
        foreach (double bound in _bounds!)
        {
            writer.WriteNumberValue(bound);
        }

        writer.WriteEndArray();
        writer.WriteStartArray(DashboardConstants.Feed.Counts);
        foreach (long count in counts)
        {
            writer.WriteNumberValue(count);
        }

        writer.WriteEndArray();
    }
}
