using Semdis.Abstractions.Results;
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The per-request state of an observed call: the probe, the provider timing, admission and the one outcome. Owned by a single request.</summary>
public interface IObserveSession
{
    /// <summary>Gets how the provider call ended.</summary>
    ChatProviderResult ProviderResult { get; }

    /// <summary>Gets the provider exception, if any.</summary>
    Exception? ProviderError { get; }

    /// <summary>Gets or sets the input tokens of the provider response.</summary>
    long? InputTokens { get; set; }

    /// <summary>Gets or sets the output tokens of the provider response.</summary>
    long? OutputTokens { get; set; }

    /// <summary>Gets or sets the model id the provider reported.</summary>
    string? ResponseModelId { get; set; }

    /// <summary>Gets a value indicating whether the request is eligible, meaning it was not bypassed.</summary>
    bool Eligible { get; }

    /// <summary>Gets a value indicating whether the outcome was already emitted.</summary>
    bool Emitted { get; }

    /// <summary>Gets the finished probe, or <see langword="null"/> while it runs, after it timed out, or when the request is not eligible.</summary>
    ChatProbe? Probe { get; }

    /// <summary>Starts the probe, when the request is eligible.</summary>
    void StartProbe();

    /// <summary>Sequential mode: waits for the probe, under the total budget, before the provider is called.</summary>
    /// <returns>A task that completes when the probe finished or the budget ran out.</returns>
    ValueTask BeforeProviderAsync();

    /// <summary>Serve mode: waits for the probe, under the total pre-provider budget, and returns it. Waits at most once per request.</summary>
    /// <returns>The probe, or <see langword="null"/> when the request is not eligible, the probe timed out or it failed to finish.</returns>
    ValueTask<ChatProbe?> AwaitProbeAsync();

    /// <summary>Gets how much of the pre-provider budget is left, never below zero.</summary>
    /// <returns>The remaining budget.</returns>
    TimeSpan RemainingPreProviderBudget();

    /// <summary>Records that the cached answer was served, so the outcome is a served kind.</summary>
    void MarkServed();

    /// <summary>
    /// Records that a hit was not served after all, so the outcome is <c>HitRejected</c> and the provider is called. It wins over an earlier
    /// <see cref="MarkServed"/>, for a hit whose answer could not be rebuilt.
    /// </summary>
    /// <param name="code">The rejection code, cut to the allowed length.</param>
    /// <param name="fallbackReason">The fallback reason (timeout or error) when the check could not decide, otherwise <see langword="null"/>.</param>
    /// <param name="fallbackStage">The stage that fell back, or <see langword="null"/> for the verifier.</param>
    void MarkHitRejected(string code, string? fallbackReason, string? fallbackStage = null);

    /// <summary>Records that the provider call is starting.</summary>
    void ProviderStarting();

    /// <summary>Records that the provider returned normally.</summary>
    void ProviderSucceeded();

    /// <summary>Records that the provider threw.</summary>
    /// <param name="exception">The exception.</param>
    void ProviderFailed(Exception exception);

    /// <summary>Records that a streaming consumer stopped before the end, if the provider was called and reported no result.</summary>
    void ProviderAbandonedIfStarted();

    /// <summary>Concurrent mode: after the provider returned, waits a bounded time for the probe.</summary>
    /// <returns>A task that completes when the probe finished or the wait ran out.</returns>
    ValueTask AfterProviderAsync();

    /// <summary>Admission: only a would-miss, or a hit that was refused and may be stored anew, with a vector, a live mode and an accepting policy stores anything.</summary>
    /// <param name="candidate">What the admission policy sees of the response.</param>
    /// <param name="answer">Reads the answer to store and the sources it cites, called only when it is stored.</param>
    /// <returns>A task that completes when admission is decided.</returns>
    ValueTask AdmitAsync(ChatAdmissionCandidate candidate, Func<CachedResponse> answer);

    /// <summary>Records that admission could not even start, for example because the provider response was malformed. The response itself is never affected.</summary>
    /// <param name="exception">The exception.</param>
    void AdmissionFailed(Exception exception);

    /// <summary>Cancels an unfinished probe and, when it already finished, adopts its result. Never waits.</summary>
    /// <returns>A task that completes at once.</returns>
    ValueTask AbandonAsync();

    /// <summary>Abandons the probe and emits the outcome after a failure.</summary>
    /// <param name="exception">The exception.</param>
    /// <returns>A task that completes when the outcome was emitted.</returns>
    ValueTask FailAsync(Exception exception);

    /// <summary>Emits the one outcome of the request. Later calls do nothing.</summary>
    void Emit();
}
