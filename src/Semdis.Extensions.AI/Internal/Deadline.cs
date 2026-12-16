namespace Semdis;

/// <summary>A deadline token driven by a <see cref="TimeProvider"/> and linked to a parent token. The parent (the caller) is never replaced by this token for provider calls.</summary>
internal readonly struct Deadline : IDisposable
{
    private readonly CancellationTokenSource? _deadline;
    private readonly CancellationTokenSource? _linked;

    private Deadline(CancellationTokenSource? deadline, CancellationTokenSource? linked, CancellationToken token)
    {
        _deadline = deadline;
        _linked = linked;
        Token = token;
    }

    public CancellationToken Token { get; }

    public bool Expired => _deadline?.IsCancellationRequested ?? false;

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

    public void Dispose()
    {
        _linked?.Dispose();
        _deadline?.Dispose();
    }
}
