using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Options;

/// <summary>Deadlines for each cache-side stage of the chat middleware. A stage that overruns is a fallback, never an error for the caller.</summary>
/// <remarks>
/// The engine's <c>FindExact</c>, <c>FindSimilar</c> and <c>TryStore</c> are synchronous, so their deadlines are detective: the elapsed
/// time is measured, a slow call is logged and counted as a timeout, and its result is discarded. They cannot be pre-empted.
/// </remarks>
public class SemdisChatTimeouts
{
    /// <summary>Gets or sets the deadline for resolving the scope.</summary>
    public TimeSpan ScopeResolution { get; set; } = ChatConstants.Defaults.Timeouts.ScopeResolution;

    /// <summary>Gets or sets the deadline for the exact lookup (detective).</summary>
    public TimeSpan ExactLookup { get; set; } = ChatConstants.Defaults.Timeouts.ExactLookup;

    /// <summary>Gets or sets the deadline for the question embedding.</summary>
    public TimeSpan Embedding { get; set; } = ChatConstants.Defaults.Timeouts.Embedding;

    /// <summary>Gets or sets the deadline for the semantic lookup (detective).</summary>
    public TimeSpan SemanticLookup { get; set; } = ChatConstants.Defaults.Timeouts.SemanticLookup;

    /// <summary>Gets or sets the deadline for admission (detective).</summary>
    public TimeSpan Admission { get; set; } = ChatConstants.Defaults.Timeouts.Admission;

    /// <summary>Gets or sets how long to wait for a concurrent probe after the provider returned. Used only when <see cref="SemdisChatOptions.ConcurrentProbe"/> is on.</summary>
    public TimeSpan MaxPostProviderWait { get; set; } = ChatConstants.Defaults.Timeouts.MaxPostProviderWait;

    /// <summary>Gets or sets the total time a sequential probe may take before the provider call. Used only when <see cref="SemdisChatOptions.ConcurrentProbe"/> is off.</summary>
    public TimeSpan TotalPreProviderBudget { get; set; } = ChatConstants.Defaults.Timeouts.TotalPreProviderBudget;

    /// <summary>
    /// Gets or sets the deadline for the hit verifier in <see cref="SemdisChatMode.Serve"/>. It runs inside <see cref="TotalPreProviderBudget"/>, so the verifier gets the smaller of this value and the time still left in that budget.
    /// </summary>
    public TimeSpan Verifier { get; set; } = ChatConstants.Defaults.Timeouts.Verifier;
}
