using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Runs the probe: resolve scope, exact lookup, embed after an exact miss, semantic lookup. Never throws: every fault becomes a field of the returned <see cref="ChatProbe"/>.</summary>
public interface IChatProbeRunner
{
    /// <summary>Runs the probe.</summary>
    /// <param name="rt">The runtime.</param>
    /// <param name="p">The prepared request.</param>
    /// <param name="probeToken">Cancelled when the probe is abandoned.</param>
    /// <param name="callerToken">The caller's token.</param>
    /// <param name="yieldFirst">
    /// Whether to hand the thread back to the caller before any work. The middleware always starts the runner on the thread pool, so it passes <see langword="false"/>;
    /// a direct caller can pass <see langword="true"/> to get the same effect without its own thread-pool hop.
    /// </param>
    /// <returns>The probe result.</returns>
    Task<ChatProbe> RunAsync(IChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken, bool yieldFirst = false);
}
