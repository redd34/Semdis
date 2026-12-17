namespace Semdis.Abstractions.Results;

/// <summary>
/// An immutable answer stored in the cache.
/// </summary>
public sealed class CachedResponse
{
    /// <summary>Initializes a new instance of the <see cref="CachedResponse"/> class.</summary>
    /// <param name="text">The answer text to store.</param>
    /// <exception cref="ArgumentNullException"><paramref name="text"/> is <see langword="null"/>.</exception>
    public CachedResponse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        Text = text;
    }

    /// <summary>Gets the answer text.</summary>
    public string Text { get; }
}
