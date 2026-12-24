namespace Semdis.Testing.SampleProvider;

/// <summary>One held call of a <see cref="SampleDatabase"/>.</summary>
public class SamplePause
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets a task that completes when the call arrives and is held.</summary>
    public Task Reached => _reached.Task;

    /// <summary>Lets the held call go on.</summary>
    public void Release() => _released.TrySetResult();

    /// <summary>Holds the calling operation until <see cref="Release"/>.</summary>
    /// <returns>A task that completes on release.</returns>
    public Task HoldAsync()
    {
        _reached.TrySetResult();
        return _released.Task;
    }
}
