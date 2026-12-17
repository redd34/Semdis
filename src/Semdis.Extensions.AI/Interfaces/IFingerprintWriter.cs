namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Writes deterministic, collision-free fields into a fingerprint. Tags must be unique per contributor.</summary>
public interface IFingerprintWriter
{
    /// <summary>Writes a string compared ordinally, without normalisation. An unpaired surrogate makes the fingerprint unavailable.</summary>
    /// <param name="tag">The field tag.</param>
    /// <param name="value">The value, or <see langword="null"/> for absent.</param>
    void WriteString(string tag, string? value);

    /// <summary>Writes an integer.</summary>
    /// <param name="tag">The field tag.</param>
    /// <param name="value">The value, or <see langword="null"/> for absent.</param>
    void WriteInt64(string tag, long? value);

    /// <summary>Writes a boolean.</summary>
    /// <param name="tag">The field tag.</param>
    /// <param name="value">The value, or <see langword="null"/> for absent.</param>
    void WriteBool(string tag, bool? value);

    /// <summary>Writes a double. Negative zero equals zero; NaN and infinity make the fingerprint unavailable.</summary>
    /// <param name="tag">The field tag.</param>
    /// <param name="value">The value, or <see langword="null"/> for absent.</param>
    void WriteDouble(string tag, double? value);
}
