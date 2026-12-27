using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI;

/// <summary>
/// A data type: the bag of replaceable parts of <see cref="SemdisChatClient"/>, assembled by <c>UseSemdis</c> or by hand. It holds init-only properties and no behavior, so it has no interface.
/// </summary>
public class SemdisChatDependencies
{
    /// <summary>Gets the options monitor. The mode and the other settings are re-read when it changes.</summary>
    public required IOptionsMonitor<SemdisChatOptions> Options { get; init; }

    /// <summary>Gets the name of the options instance to read from <see cref="Options"/>.</summary>
    public required string OptionsName { get; init; }

    /// <summary>Gets the per-request scope resolver.</summary>
    public required ISemdisChatScopeResolver ScopeResolver { get; init; }

    /// <summary>
    /// Gets the function that finds the question in the text of the user message, or <see langword="null"/> when the whole text is the question.
    /// See <see cref="ISemdisChatBuilder.UseQuestionSelector"/>.
    /// </summary>
    public Func<string, Range?>? QuestionSelector { get; init; }

    /// <summary>Gets the eligibility policy.</summary>
    public required IChatEligibilityPolicy Eligibility { get; init; }

    /// <summary>Gets the request fingerprinter.</summary>
    public required IChatRequestFingerprinter Fingerprinter { get; init; }

    /// <summary>Gets the admission policy.</summary>
    public IChatAdmissionPolicy Admission { get; init; } = DefaultChatAdmissionPolicy.Instance;

    /// <summary>Gets the provider of the application's own sources, or <see langword="null"/> when only citations are saved. It is not asked when the cache saves no sources.</summary>
    public IChatSourceProvider? SourceProvider { get; init; }

    /// <summary>Gets the outcome observers.</summary>
    public IReadOnlyList<ISemdisChatObserver> Observers { get; init; } = [];

    /// <summary>Gets the probe runner.</summary>
    public IChatProbeRunner ProbeRunner { get; init; } = ChatProbeRunner.Default;

    /// <summary>Gets the hit verifier of <see cref="SemdisChatMode.Serve"/>, or <see langword="null"/> to serve every hit without a second check.</summary>
    public IChatHitVerifier? Verifier { get; init; }

    /// <summary>Gets the factory that rebuilds a response from a cached answer in <see cref="SemdisChatMode.Serve"/>.</summary>
    public IChatReplayFactory Replay { get; init; } = ChatReplayFactory.Instance;

    /// <summary>Gets the logger factory, or <see langword="null"/> for no logging.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    /// <summary>Gets the time provider that drives deadlines and durations.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
