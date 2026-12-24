using System.Diagnostics.CodeAnalysis;
using Semdis.Constants;

namespace Semdis.Resilience;

/// <summary>
/// The deadline of the store and embedder calls that the current code makes. A cancelled token does not say why it was cancelled, so a caller that
/// knows its deadline sets <see cref="Current"/>, and a circuit breaker can tell a timeout from a caller that gave up.
/// </summary>
/// <remarks>The chat middleware sets it for each of its stages. Set it inside an <c>async</c> method: what it sets ends with that method.</remarks>
/// <param name="timeProvider">The clock of the deadline.</param>
/// <param name="timeout">The time the calls may take, counted from now, or <see cref="Timeout.InfiniteTimeSpan"/> for no limit.</param>
/// <param name="timer">A token that is cancelled when the deadline passes, and for no other reason. It may fire a little before the clock says so.</param>
[Experimental(SemdisConstants.Diagnostics.ExperimentalId)]
public class CallDeadline(TimeProvider timeProvider, TimeSpan timeout, CancellationToken timer = default)
{
    private static readonly AsyncLocal<CallDeadline?> s_current = new();
    private readonly long _start = timeProvider.GetTimestamp();
    private volatile bool _passed;

    /// <summary>Gets or sets the deadline of the calls made from here. <see langword="null"/> when none is known.</summary>
    public static CallDeadline? Current
    {
        get => s_current.Value;
        set => s_current.Value = value;
    }

    /// <summary>Gets a value indicating whether the deadline has passed.</summary>
    public bool HasPassed => _passed || timer.IsCancellationRequested || (timeout != Timeout.InfiniteTimeSpan && timeProvider.GetElapsedTime(_start) >= timeout);

    /// <summary>Says that the deadline has passed. For a caller with a timer of its own. Call it before you cancel the token of the call.</summary>
    public void MarkPassed() => _passed = true;
}
