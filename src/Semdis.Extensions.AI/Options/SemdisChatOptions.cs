using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Options;

/// <summary>Options of the chat middleware for one named cache. Bound from <c>Semdis:Defaults:Chat</c> then <c>Semdis:Caches:{name}:Chat</c>.</summary>
public class SemdisChatOptions
{
    /// <summary>Gets or sets the mode. Reloadable at run time: it applies to the next request.</summary>
    public SemdisChatMode Mode { get; set; } = ChatConstants.Defaults.Options.Mode;

    /// <summary>Gets or sets a value indicating whether the probe runs concurrently with the provider call (adds about zero latency) instead of before it.</summary>
    public bool ConcurrentProbe { get; set; } = ChatConstants.Defaults.Options.ConcurrentProbe;

    /// <summary>
    /// Gets or sets a value indicating whether streaming calls are observed (pass-through plus admission on clean completion) or, in <see cref="SemdisChatMode.Serve"/>, served and replayed.
    /// When <see langword="false"/> they bypass.
    /// </summary>
    public bool ObserveStreaming { get; set; } = ChatConstants.Defaults.Options.ObserveStreaming;

    /// <summary>Gets or sets how many characters each update carries when a cached answer is replayed as a stream in <see cref="SemdisChatMode.Serve"/>, in [1, 4096].</summary>
    public int ReplayChunkChars { get; set; } = ChatConstants.Defaults.Options.ReplayChunkChars;

    /// <summary>
    /// Gets or sets the lowest similarity at which <see cref="SemdisChatMode.Serve"/> returns a semantic hit, in (0, 1]. A semantic hit below it is not served:
    /// the provider is called once and the outcome is <c>HitRejected</c> with code <c>below_serve_threshold</c>. Exact hits are not affected.
    /// <see langword="null"/> (the default) serves every hit the cache finds, at the cache's own threshold. It cannot be below the cache's threshold.
    /// Reloadable at run time: it applies to the next request.
    /// </summary>
    public float? ServeSimilarityThreshold { get; set; }

    /// <summary>
    /// Gets or sets how many semantic matches <see cref="SemdisChatMode.Serve"/> may try for one request, in [1, 8]. With the default, 1, only the closest
    /// cached question counts. With more, the next closest is tried when the one before it is refused, by the hit verifier or because it is too old, for example.
    /// The answer that is served passes every check itself.
    /// All verifier calls of a request share <see cref="SemdisChatTimeouts.Verifier"/>, so raise that too when the verifier is slow, such as one that asks a model.
    /// A cache that exposes no engine always gives one. Reloadable at run time: it applies to the next request.
    /// </summary>
    public int MaxCandidates { get; set; } = ChatConstants.Defaults.Options.MaxCandidates;

    /// <summary>
    /// Gets or sets how close a cached question must be for a miss to report it as a near miss, in (0, 1] and below the threshold of the cache.
    /// The outcome then has <see cref="Observation.ChatCacheOutcome.NearMissSimilarity"/>, to see whether a lower threshold would find more. A near miss is never
    /// served and never counts as a hit. <see langword="null"/> (the default) does not look for one. With a database store it can make the lookup of a miss slower.
    /// A cache that exposes no engine reports none. Reloadable at run time: it applies to the next request.
    /// </summary>
    public float? NearMissFloor { get; set; }

    /// <summary>
    /// Gets or sets the oldest answer that <see cref="SemdisChatMode.Serve"/> returns, counted from when it was stored. An older hit, exact or semantic,
    /// is not served: the provider is called once, its answer is stored, and the outcome is <c>HitRejected</c> with code <c>too_old</c>.
    /// Unlike <see cref="EntryTimeToLive"/> it also applies to answers that are stored already. <see langword="null"/> (the default) sets no limit.
    /// An answer of unknown age is not served either (<c>age_unknown</c>), so with a store of your own whose entry ids do not say when they were made nothing is served.
    /// Use minutes rather than seconds: the clocks of two servers can differ. Reloadable at run time: it applies to the next request.
    /// </summary>
    public TimeSpan? MaxServedAge { get; set; }

    /// <summary>Gets or sets the highest temperature that is still eligible, in [0, 2].</summary>
    public float MaxTemperature { get; set; } = ChatConstants.Defaults.Options.MaxTemperature;

    /// <summary>Gets or sets what happens to requests without a temperature.</summary>
    public UnsetTemperaturePolicy UnsetTemperature { get; set; } = ChatConstants.Defaults.Options.UnsetTemperature;

    /// <summary>
    /// Gets or sets a value indicating whether the full exception (message and stack trace) of a cache, scope-resolver or observer failure is written to a debug log (event 2012). Off by default and independent of <see cref="CaptureText"/>:
    /// exception messages can contain question text, tenant ids, endpoints or credentials. Turn it on only while diagnosing.
    /// </summary>
    public bool CaptureFailureDetail { get; set; }

    /// <summary>Gets or sets the longest eligible question, in characters.</summary>
    public int MaxQuestionChars { get; set; } = ChatConstants.Defaults.Options.MaxQuestionChars;

    /// <summary>
    /// Gets or sets the longest question matched by meaning, in characters. A longer question is still cached, but only an identical one hits.
    /// In a long prompt the shared text (a pasted document, say) outweighs the question in the vector, so different questions about it look alike. Put shared text in a system message or in the instructions instead.
    /// </summary>
    public int MaxSemanticQuestionChars { get; set; } = ChatConstants.Defaults.Options.MaxSemanticQuestionChars;

    /// <summary>Gets or sets the longest response admitted, in characters. A longer response is not admitted.</summary>
    public int MaxAdmitChars { get; set; } = ChatConstants.Defaults.Options.MaxAdmitChars;

    /// <summary>Gets or sets the accumulation cap for streamed text. Past it the stream still passes through but nothing is admitted.</summary>
    public int MaxStreamBufferChars { get; set; } = ChatConstants.Defaults.Options.MaxStreamBufferChars;

    /// <summary>Gets or sets a value indicating whether only responses that finished with <c>Stop</c> are admitted.</summary>
    public bool RequireFinishReasonStop { get; set; } = ChatConstants.Defaults.Options.RequireFinishReasonStop;

    /// <summary>Gets or sets a value indicating whether a request with no provider and model identity may be fingerprinted. When <see langword="false"/> it bypasses.</summary>
    public bool AllowUnknownProvider { get; set; }

    /// <summary>Gets or sets an identity that replaces the provider name in the fingerprint.</summary>
    public string? ProviderIdentityOverride { get; set; }

    /// <summary>Gets or sets an application-level salt, such as a prompt template version, mixed into the fingerprint.</summary>
    public string? FingerprintSalt { get; set; }

    /// <summary>Gets or sets the time to live of admitted entries. <see langword="null"/> uses the cache default.</summary>
    public TimeSpan? EntryTimeToLive { get; set; }

    /// <summary>Gets the stage deadlines.</summary>
    public SemdisChatTimeouts Timeouts { get; } = new();

    /// <summary>Gets the switches of the built-in bypass rules.</summary>
    public SemdisChatBypassToggles Bypass { get; } = new();

    /// <summary>Gets the <c>AdditionalProperties</c> keys that are safe to ignore for isolation: their values are mixed into the fingerprint.</summary>
    public ISet<string> TrustedAdditionalProperties { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>Gets or sets a value indicating whether question text may be captured into the outcome, an activity tag and a debug log. The question a hit matched, or a near miss was close to, is added to the outcome only (<see cref="Observation.ChatCacheOutcome.MatchedQuestion"/>, <see cref="Observation.ChatCacheOutcome.NearMissQuestion"/>). Off by default. It does not enable exception detail logging (see <see cref="CaptureFailureDetail"/>).</summary>
    public bool CaptureText { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether a would-be semantic hit in <see cref="SemdisChatMode.Observe"/> hands both questions and both answers to the observers
    /// (<see cref="Observation.ChatCacheOutcome.Review"/>), to be checked for a threshold. Off by default.
    /// <b>The cached question and answer can be the words of another user in the same scope.</b> They are on the outcome only, never in metrics, traces or logs,
    /// but an observer that logs the whole outcome logs them too. It does not need <see cref="CaptureText"/>.
    /// Raise <see cref="MaxCapturedChars"/> with it: an answer that is cut can mislead whoever checks it.
    /// </summary>
    public bool CaptureReviewSamples { get; set; }

    /// <summary>Gets or sets the longest captured text, in characters, in [1, 4096]: a question, or an answer in a review sample.</summary>
    public int MaxCapturedChars { get; set; } = ChatConstants.Defaults.Options.MaxCapturedChars;

    /// <summary>Gets or sets the minimum interval between repeated warning logs of the same kind.</summary>
    public TimeSpan LogThrottle { get; set; } = ChatConstants.Defaults.Options.LogThrottle;

    /// <summary>Gets or sets a binding failure recorded by the configuration layer; it makes the options invalid without throwing inside the options monitor.</summary>
    internal string? ConfigurationError { get; set; }

    // The probe of a concurrent Observe request runs beside the provider call. Every other probe holds the caller up, so it keeps the short deadline.
    internal TimeSpan EmbeddingLimit => Mode == SemdisChatMode.Observe && ConcurrentProbe && Timeouts.ObserveEmbedding > Timeouts.Embedding
        ? Timeouts.ObserveEmbedding
        : Timeouts.Embedding;

    // An unknown age is not young enough: comparing null gives false.
    internal bool ServesAge(TimeSpan? age) => MaxServedAge is not { } max || age <= max;

    internal SemdisChatOptions Clone()
    {
        var copy = new SemdisChatOptions
        {
            Mode = Mode,
            ConcurrentProbe = ConcurrentProbe,
            ObserveStreaming = ObserveStreaming,
            ReplayChunkChars = ReplayChunkChars,
            ServeSimilarityThreshold = ServeSimilarityThreshold,
            MaxCandidates = MaxCandidates,
            NearMissFloor = NearMissFloor,
            MaxServedAge = MaxServedAge,
            MaxTemperature = MaxTemperature,
            UnsetTemperature = UnsetTemperature,
            MaxQuestionChars = MaxQuestionChars,
            MaxSemanticQuestionChars = MaxSemanticQuestionChars,
            MaxAdmitChars = MaxAdmitChars,
            MaxStreamBufferChars = MaxStreamBufferChars,
            RequireFinishReasonStop = RequireFinishReasonStop,
            AllowUnknownProvider = AllowUnknownProvider,
            ProviderIdentityOverride = ProviderIdentityOverride,
            FingerprintSalt = FingerprintSalt,
            EntryTimeToLive = EntryTimeToLive,
            CaptureText = CaptureText,
            CaptureReviewSamples = CaptureReviewSamples,
            CaptureFailureDetail = CaptureFailureDetail,
            MaxCapturedChars = MaxCapturedChars,
            LogThrottle = LogThrottle,
            ConfigurationError = ConfigurationError,
        };
        CopyInto(Timeouts, copy.Timeouts);
        CopyInto(Bypass, copy.Bypass);
        foreach (string key in TrustedAdditionalProperties)
        {
            copy.TrustedAdditionalProperties.Add(key);
        }

        return copy;
    }

    private static void CopyInto(SemdisChatTimeouts from, SemdisChatTimeouts to)
    {
        to.ScopeResolution = from.ScopeResolution;
        to.ExactLookup = from.ExactLookup;
        to.Embedding = from.Embedding;
        to.ObserveEmbedding = from.ObserveEmbedding;
        to.SemanticLookup = from.SemanticLookup;
        to.Admission = from.Admission;
        to.MaxPostProviderWait = from.MaxPostProviderWait;
        to.TotalPreProviderBudget = from.TotalPreProviderBudget;
        to.Verifier = from.Verifier;
    }

    private static void CopyInto(SemdisChatBypassToggles from, SemdisChatBypassToggles to)
    {
        to.Tools = from.Tools;
        to.NonTextContent = from.NonTextContent;
        to.ConversationId = from.ConversationId;
        to.MultiTurn = from.MultiTurn;
        to.Temperature = from.Temperature;
        to.RawRepresentation = from.RawRepresentation;
        to.UnknownAdditionalProperties = from.UnknownAdditionalProperties;
        to.BackgroundResponses = from.BackgroundResponses;
    }
}
