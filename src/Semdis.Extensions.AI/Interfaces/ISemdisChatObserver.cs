using Semdis.Extensions.AI.Observation;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Receives one outcome per request, for measuring savings or exporting traces.</summary>
public interface ISemdisChatObserver
{
    /// <summary>Called inline, once per request (also for bypasses, failures and cancellations). Must be fast and must not block. Exceptions are caught, counted and logged; they never reach the caller.</summary>
    /// <param name="outcome">The outcome.</param>
    void OnOutcome(in ChatCacheOutcome outcome);
}
