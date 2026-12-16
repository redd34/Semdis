using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>The replaceable parts of <see cref="SemdisChatClient"/>, assembled by <c>UseSemdis</c> or by hand.</summary>
public sealed class SemdisChatDependencies
{
    /// <summary>Gets the options monitor. The mode and the other settings are re-read when it changes.</summary>
    public required IOptionsMonitor<SemdisChatOptions> Options { get; init; }

    /// <summary>Gets the name of the options instance to read from <see cref="Options"/>.</summary>
    public required string OptionsName { get; init; }

    /// <summary>Gets the per-request scope resolver.</summary>
    public required ISemdisChatScopeResolver ScopeResolver { get; init; }

    /// <summary>Gets the eligibility policy.</summary>
    public required IChatEligibilityPolicy Eligibility { get; init; }

    /// <summary>Gets the request fingerprinter.</summary>
    public required IChatRequestFingerprinter Fingerprinter { get; init; }

    /// <summary>Gets the admission policy.</summary>
    public IChatAdmissionPolicy Admission { get; init; } = DefaultChatAdmissionPolicy.Instance;

    /// <summary>Gets the outcome observers.</summary>
    public IReadOnlyList<ISemdisChatObserver> Observers { get; init; } = [];

    /// <summary>Gets the logger factory, or <see langword="null"/> for no logging.</summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    /// <summary>Gets the time provider that drives deadlines and durations.</summary>
    public TimeProvider TimeProvider { get; init; } = TimeProvider.System;
}
