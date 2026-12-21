using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Runs the probe: resolve scope, exact lookup, embed after an exact miss, semantic lookup. Never throws: every fault becomes a field of the returned <see cref="ChatProbe"/>.</summary>
public interface IChatProbeRunner
{
    /// <summary>Runs the probe. The middleware always calls it on the thread pool, never on the caller's thread, and waits for it only within its budget.</summary>
    /// <param name="rt">The runtime.</param>
    /// <param name="p">The prepared request.</param>
    /// <param name="probeToken">Cancelled when the probe is abandoned.</param>
    /// <param name="callerToken">The caller's token.</param>
    /// <returns>The probe result.</returns>
    Task<ChatProbe> RunAsync(IChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken);
}
