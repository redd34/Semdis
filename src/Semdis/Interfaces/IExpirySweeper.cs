using Semdis.Abstractions.Interfaces;

namespace Semdis.Interfaces;

/// <summary>Removes the expired entries of one cache in the background. The container creates one for each cache and disposes it on shutdown.</summary>
/// <remarks>Disposing asynchronously cancels a running sweep and waits for it to end. Disposing synchronously cancels it without waiting.</remarks>
public interface IExpirySweeper : IAsyncDisposable, IDisposable
{
    /// <summary>Starts sweeping <paramref name="cache"/> and returns at once. Call it one time.</summary>
    /// <param name="cache">The cache to sweep.</param>
    /// <exception cref="InvalidOperationException">The sweeper was started before.</exception>
    void Start(ISemdisCache cache);
}
