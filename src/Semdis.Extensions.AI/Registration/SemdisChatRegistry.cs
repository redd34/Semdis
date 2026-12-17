using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Registration;

/// <summary>The default <see cref="ISemdisChatRegistry"/>: the caches that <c>AddSemdisChat</c> was called for.</summary>
public class SemdisChatRegistry : ISemdisChatRegistry
{
    /// <inheritdoc/>
    public IList<string> Names { get; } = [];
}
