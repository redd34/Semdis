using System.Text.Json;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The binary canonical stream behind the fingerprint. Every field is <c>[tag, 0x00][presence][value]</c> so nothing can shift into a neighbour.</summary>
public interface ICanonicalWriter : IFingerprintWriter
{
    /// <summary>Gets a value indicating whether something was written that makes the fingerprint unavailable.</summary>
    bool Unavailable { get; }

    /// <summary>Makes the fingerprint unavailable.</summary>
    void MarkUnavailable();

    /// <summary>Creates a writer for one contributor, whose tags are prefixed with its name and must be unique.</summary>
    /// <param name="name">The contributor name.</param>
    /// <returns>The writer. It shares the stream and the unavailable flag with this writer.</returns>
    ICanonicalWriter ForContributor(string name);

    /// <summary>Writes raw bytes without a tag.</summary>
    /// <param name="bytes">The bytes.</param>
    void WriteRaw(ReadOnlySpan<byte> bytes);

    /// <summary>Writes a count-prefixed list of strings in the given order.</summary>
    /// <param name="tag">The field tag.</param>
    /// <param name="values">The values, or <see langword="null"/> for absent.</param>
    void WriteStringList(string tag, IReadOnlyList<string>? values);

    /// <summary>Writes a JSON element in a canonical form: object keys sorted ordinally, no whitespace, number tokens copied verbatim.</summary>
    /// <param name="tag">The field tag.</param>
    /// <param name="value">The value, or <see langword="null"/> for absent.</param>
    void WriteJson(string tag, JsonElement? value);

    /// <summary>Computes the SHA-256 of everything written, as lowercase hex.</summary>
    /// <returns>The hash.</returns>
    string Hash();
}
