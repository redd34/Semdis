using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Options;

/// <summary>Deadlines for each cache-side stage of the chat middleware. A stage that overruns is a fallback, never an error for the caller.</summary>
/// <remarks>
/// <para>
/// The store stages (exact lookup, semantic lookup, admission) give the store a token that is cancelled at the stage deadline, and stop waiting at
/// the deadline even when the store ignores the token. The exact lookup stage reads the scope version and then looks up the question, so with a
/// database store <see cref="ExactLookup"/> covers two round trips. A cache that exposes no engine runs its lookup as one stage under the sum of
/// <see cref="ExactLookup"/>, <see cref="Embedding"/> and <see cref="SemanticLookup"/>, and stops waiting at that deadline in the same way.
/// </para>
/// <para>
/// A lookup that completes synchronously, like the in-memory store's, cannot be pre-empted: a store that blocks its thread is bounded only by the
/// probe-level wait (<see cref="TotalPreProviderBudget"/> or <see cref="MaxPostProviderWait"/>), not per stage. A lookup by the engine's store
/// that completes after its deadline is logged, counted as a timeout and its result discarded. Admission runs off the caller's thread, so even a
/// write that blocks never holds the response past <see cref="Admission"/>.
/// </para>
/// </remarks>
public class SemdisChatTimeouts
{
    /// <summary>Gets or sets the deadline for resolving the scope.</summary>
    public TimeSpan ScopeResolution { get; set; } = ChatConstants.Defaults.Timeouts.ScopeResolution;

    /// <summary>Gets or sets the deadline for the exact lookup stage: reading the scope version, then the exact lookup.</summary>
    public TimeSpan ExactLookup { get; set; } = ChatConstants.Defaults.Timeouts.ExactLookup;

    /// <summary>
    /// Gets or sets the deadline for the question embedding. <see cref="SemdisChatMode.Observe"/> with <see cref="SemdisChatOptions.ConcurrentProbe"/> on
    /// uses <see cref="ObserveEmbedding"/> instead, if that is longer.
    /// </summary>
    public TimeSpan Embedding { get; set; } = ChatConstants.Defaults.Timeouts.Embedding;

    /// <summary>
    /// Gets or sets the longer deadline for the question embedding in <see cref="SemdisChatMode.Observe"/> with <see cref="SemdisChatOptions.ConcurrentProbe"/> on.
    /// The embedding then runs beside the provider call, so nobody waits for it, and a slow embedder still gets its answers measured and stored.
    /// Once the provider has answered, the probe is cancelled after <see cref="MaxPostProviderWait"/> as always.
    /// A value of <see cref="Embedding"/> or lower turns this off. A cache that exposes no engine does not use it.
    /// </summary>
    public TimeSpan ObserveEmbedding { get; set; } = ChatConstants.Defaults.Timeouts.ObserveEmbedding;

    /// <summary>Gets or sets the deadline for the semantic lookup.</summary>
    public TimeSpan SemanticLookup { get; set; } = ChatConstants.Defaults.Timeouts.SemanticLookup;

    /// <summary>Gets or sets the deadline for admission (storing the provider's answer).</summary>
    public TimeSpan Admission { get; set; } = ChatConstants.Defaults.Timeouts.Admission;

    /// <summary>Gets or sets how long to wait for a concurrent probe after the provider returned. Used only when <see cref="SemdisChatOptions.ConcurrentProbe"/> is on.</summary>
    public TimeSpan MaxPostProviderWait { get; set; } = ChatConstants.Defaults.Timeouts.MaxPostProviderWait;

    /// <summary>Gets or sets the total time a sequential probe may take before the provider call. Used only when <see cref="SemdisChatOptions.ConcurrentProbe"/> is off.</summary>
    public TimeSpan TotalPreProviderBudget { get; set; } = ChatConstants.Defaults.Timeouts.TotalPreProviderBudget;

    /// <summary>
    /// Gets or sets the deadline for the hit verifier in <see cref="SemdisChatMode.Serve"/>. It runs inside <see cref="TotalPreProviderBudget"/>, so the verifier gets the smaller of this value and the time still left in that budget.
    /// It is one deadline for all the matches of a request that are checked (<see cref="SemdisChatOptions.MaxCandidates"/>), not one for each.
    /// </summary>
    public TimeSpan Verifier { get; set; } = ChatConstants.Defaults.Timeouts.Verifier;
}
