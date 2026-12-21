namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>Blocks the calling thread synchronously until the test releases it, the way a slow synchronous store, embedder or resolver would.</summary>
internal sealed class SyncBlock : IDisposable
{
    private readonly ManualResetEventSlim _release = new();
    private int _holding;
    private int _returned;
    private int _disposed;

    /// <summary>Gets a task that completes when a thread starts to block.</summary>
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets a value indicating whether a blocked thread was let go.</summary>
    public bool Returned => Volatile.Read(ref _returned) != 0;

    /// <summary>Blocks until released. The ten-second cap only stops a broken build from hanging the run.</summary>
    public void Hold()
    {
        Interlocked.Increment(ref _holding);
        Entered.TrySetResult();
        try
        {
            _release.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
        }
        finally
        {
            Interlocked.Exchange(ref _returned, 1);
            Interlocked.Decrement(ref _holding);
        }
    }

    /// <summary>Lets every blocked thread go.</summary>
    public void Release() => _release.Set();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _release.Set();
        SpinWait.SpinUntil(() => Volatile.Read(ref _holding) == 0, TimeSpan.FromSeconds(10));
        _release.Dispose();
    }
}
