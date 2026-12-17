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
