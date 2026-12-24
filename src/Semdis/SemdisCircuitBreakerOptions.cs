using System.ComponentModel.DataAnnotations;
using Semdis.Constants;

namespace Semdis;

/// <summary>Settings of the circuit breakers in front of the store and the embedder, turned on with <c>AddCircuitBreaker()</c>. Read once per cache, when it is created.</summary>
public class SemdisCircuitBreakerOptions
{
    /// <summary>
    /// Gets or sets how many calls in a row must fail before the store or embedder is no longer called. Default 5. A call that
    /// was cancelled counts only if it was too slow, see <see cref="MinCancelledCallDuration"/>. Any answer starts the count again.
    /// </summary>
    [Range(1, int.MaxValue)]
    public int FailureThreshold { get; set; } = SemdisConstants.Defaults.FailureThreshold;

    /// <summary>
    /// Gets or sets how long it is then left alone, from 1 second to 1 day. Default 30 seconds. After that one call goes through: if it
    /// succeeds, all calls do again; if not, the next one goes through this long after it.
    /// </summary>
    [Range(typeof(TimeSpan), SemdisConstants.Limits.MinBreakDuration, SemdisConstants.Limits.MaxBreakDuration, ParseLimitsInInvariantCulture = true)]
    public TimeSpan BreakDuration { get; set; } = SemdisConstants.Defaults.BreakDuration;

    /// <summary>
    /// Gets or sets how long a call must have run for its cancellation to count as a failure, up to 1 day. Default 1 second. A cancelled token does not
    /// say whether a timeout or a user cancelled it, so a call cancelled earlier than this counts neither as a failure nor as an answer. Set it to your own
    /// timeout if that is shorter, or to zero to count every cancelled call. The chat middleware needs no setting: its deadlines always count.
    /// </summary>
    [Range(typeof(TimeSpan), SemdisConstants.Limits.MinCancelledCallDurationFrom, SemdisConstants.Limits.MinCancelledCallDurationTo, ParseLimitsInInvariantCulture = true)]
    public TimeSpan MinCancelledCallDuration { get; set; } = SemdisConstants.Defaults.MinCancelledCallDuration;
}
