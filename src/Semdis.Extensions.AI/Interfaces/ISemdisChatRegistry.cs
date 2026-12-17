namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The caches that <c>AddSemdisChat</c> was called for. Register an implementation before <c>AddSemdisChat</c> to replace the default.</summary>
public interface ISemdisChatRegistry
{
    /// <summary>Gets the cache names, in registration order.</summary>
    IList<string> Names { get; }
}
