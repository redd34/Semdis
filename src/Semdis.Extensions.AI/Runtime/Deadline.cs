using Semdis.Resilience;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>A deadline token driven by a <see cref="TimeProvider"/> and linked to a parent token. The parent (the caller) is never replaced by this token for provider calls.</summary>
public readonly struct Deadline : IDisposable, IEquatable<Deadline>
{
    private readonly CancellationTokenSource? _deadline;
    private readonly CancellationTokenSource? _linked;

    private Deadline(CancellationTokenSource? deadline, CancellationTokenSource? linked, CancellationToken token)
    {
        _deadline = deadline;
        _linked = linked;
        Token = token;
    }

    /// <summary>Gets the token that is cancelled when the deadline passes or the parent is cancelled.</summary>
    public CancellationToken Token { get; }

    /// <summary>Gets a value indicating whether the deadline itself passed.</summary>
    public bool Expired => _deadline?.IsCancellationRequested ?? false;

    /// <summary>Starts a deadline.</summary>
    /// <param name="timeProvider">The time provider that drives the deadline.</param>
    /// <param name="timeout">The timeout, or <see cref="Timeout.InfiniteTimeSpan"/> for none.</param>
    /// <param name="parent">The parent token.</param>
    /// <returns>The deadline. Dispose it to release the linked sources.</returns>
    public static Deadline Start(TimeProvider timeProvider, TimeSpan timeout, CancellationToken parent)
    {
        if (timeout == Timeout.InfiniteTimeSpan)
        {
            return new Deadline(null, null, parent);
        }

        CancellationTokenSource deadline = new(timeout, timeProvider);
        CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(parent, deadline.Token);
        return new Deadline(deadline, linked, linked.Token);
    }

    /// <summary>
    /// Starts a deadline with no clock of its own: its token is cancelled when the parent is, or by <see cref="ReleaseAfter"/>. For a caller that races
    /// the work against the clock itself only when the work goes asynchronous, so work that completes synchronously never starts a timer.
    /// </summary>
    /// <param name="parent">The parent token.</param>
    /// <returns>The deadline. Dispose it, or hand it to <see cref="ReleaseAfter"/>.</returns>
    internal static Deadline Linked(CancellationToken parent)
    {
        CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(parent);
        return new Deadline(null, linked, linked.Token);
    }

    /// <summary>
    /// Tells the circuit breakers about this deadline, for the calls made by the current <c>async</c> method, so that they can tell a timeout from a
    /// caller that left or a probe that was stopped.
    /// </summary>
    /// <param name="timeProvider">The time provider that drives the deadline.</param>
    /// <param name="timeout">The timeout.</param>
    /// <returns>What the breakers see. A caller that races the call against the clock marks it when the clock wins.</returns>
    internal CallDeadline Announce(TimeProvider timeProvider, TimeSpan timeout)
    {
        var deadline = new CallDeadline(timeProvider, timeout, _deadline?.Token ?? CancellationToken.None);
        CallDeadline.Current = deadline;
        return deadline;
    }

    /// <summary>Determines whether two deadlines are the same deadline.</summary>
    /// <param name="left">The first deadline.</param>
    /// <param name="right">The second deadline.</param>
    /// <returns><see langword="true"/> when they are equal.</returns>
    public static bool operator ==(Deadline left, Deadline right) => left.Equals(right);

    /// <summary>Determines whether two deadlines are different deadlines.</summary>
    /// <param name="left">The first deadline.</param>
    /// <param name="right">The second deadline.</param>
    /// <returns><see langword="true"/> when they are different.</returns>
    public static bool operator !=(Deadline left, Deadline right) => !left.Equals(right);

    /// <summary>
    /// Releases the deadline once <paramref name="task"/>, which was given <see cref="Token"/>, can no longer observe it.
    /// When the task already ended the sources are released at once. Otherwise the token is cancelled now, so a task that honours it stops,
    /// and the sources are released only when the task ends, so the task never sees a disposed token. A fault of the task is always observed,
    /// so it never surfaces as an unobserved task exception.
    /// </summary>
    /// <remarks>
    /// Contract: call it exactly once, instead of <see cref="Dispose"/>, never together with a <c>using</c> declaration, because it takes over the
    /// release. It is internal so only the middleware, which follows that contract, can call it.
    /// </remarks>
    /// <param name="task">The task that received the token.</param>
    internal void ReleaseAfter(Task task)
    {
        ArgumentNullException.ThrowIfNull(task);
        if (task.IsCompleted)
        {
            GC.KeepAlive(task.Exception); // reading it marks a fault as observed
            Dispose();
            return;
        }

        // Callbacks registered on the token run on the thread pool, never on the caller's thread, and their faults are observed below.
        Task canceled = _linked?.CancelAsync() ?? Task.CompletedTask;
        _ = Task.WhenAll(task, canceled).ContinueWith(
            static (all, state) => Release(all, ((Task, Task, Deadline))state!),
            (task, canceled, this),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    // Reading Exception marks a fault as observed.
    private static void Release(Task all, (Task Work, Task Cancel, Deadline Deadline) state)
    {
        GC.KeepAlive(all.Exception);
        GC.KeepAlive(state.Work.Exception);
        GC.KeepAlive(state.Cancel.Exception);
        state.Deadline.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _linked?.Dispose();
        _deadline?.Dispose();
    }

    /// <inheritdoc/>
    public bool Equals(Deadline other) => ReferenceEquals(_deadline, other._deadline) && ReferenceEquals(_linked, other._linked) && Token.Equals(other.Token);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is Deadline other && Equals(other);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(_deadline, _linked, Token);
}
