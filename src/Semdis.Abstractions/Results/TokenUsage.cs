using System.Globalization;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Results;

/// <summary>The tokens of the provider call that made an answer, as the provider reported them. A number it did not report is <see langword="null"/>.</summary>
public sealed record TokenUsage
{
    /// <summary>Gets the tokens the provider read.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Gets the tokens the provider wrote.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>Writes the usage as one short text for a store to keep beside the answer. Treat it as opaque and read it back with <see cref="Deserialize"/>.</summary>
    /// <returns>The text.</returns>
    public string Serialize() => string.Create(CultureInfo.InvariantCulture, $"{InputTokens}{AbstractionsConstants.Usage.Separator}{OutputTokens}");

    /// <summary>Reads what <see cref="Serialize"/> returned. Never throws: an answer is still good when its usage cannot be read.</summary>
    /// <param name="text">The text, or <see langword="null"/>.</param>
    /// <returns>The usage, or <see langword="null"/> when there is no text, or it cannot be read. A negative number cannot be read.</returns>
    public static TokenUsage? Deserialize(string? text)
    {
        // Parts after the second are ignored, so a later version can add a number.
        string[] parts = text?.Split(AbstractionsConstants.Usage.Separator) ?? [];
        return parts.Length >= 2 && TryRead(parts[0], out long? input) && TryRead(parts[1], out long? output)
            ? new TokenUsage { InputTokens = input, OutputTokens = output }
            : null;
    }

    private static bool TryRead(string part, out long? tokens)
    {
        bool isNumber = long.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out long number);
        tokens = isNumber ? number : null;
        return isNumber || part.Length == 0;
    }
}
