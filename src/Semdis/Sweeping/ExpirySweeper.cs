using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.Sweeping;

/// <summary>The default <see cref="IExpirySweeper"/>: calls <see cref="ISemdisCache.CompactAsync"/> on a timer until it is disposed.</summary>
/// <param name="options">The interval and the error handler.</param>
/// <param name="timeProvider">The clock behind the timer. The system clock if none is given.</param>
public class ExpirySweeper(IOptions<SemdisSweeperOptions> options, TimeProvider? timeProvider = null) : IExpirySweeper
{
    private readonly CancellationTokenSource _stopping = new();
    private Task? _sweeping;

    /// <inheritdoc/>
    public virtual void Start(ISemdisCache cache)
    {
        ArgumentNullException.ThrowIfNull(cache);
        if (_sweeping is not null)
        {
            throw new InvalidOperationException(SemdisConstants.Messages.SweeperAlreadyStarted);
        }

        SemdisSweeperOptions settings = options.Value;
        var timer = new PeriodicTimer(settings.Interval, timeProvider ?? TimeProvider.System);
        CancellationToken stopping = _stopping.Token;

        // The cache may be created inside a request. Its trace and other ambient state must not follow every later sweep.
        using AsyncFlowControl? flow = ExecutionContext.IsFlowSuppressed() ? null : ExecutionContext.SuppressFlow();
        _sweeping = Task.Run(() => SweepAsync(cache, timer, settings.OnError, stopping), CancellationToken.None);
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        Dispose(disposing: true);
        await (_sweeping ?? Task.CompletedTask).ConfigureAwait(false);
        GC.SuppressFinalize(this);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Cancels the running sweep and stops the timer.</summary>
    /// <param name="disposing"><see langword="true"/> when called from <see cref="Dispose()"/>.</param>
    protected virtual void Dispose(bool disposing)
    {
        if (disposing && !_stopping.IsCancellationRequested)
        {
            _stopping.Cancel();
            _stopping.Dispose();
        }
    }

    private static async Task SweepAsync(ISemdisCache cache, PeriodicTimer timer, Action<string, Exception>? onError, CancellationToken stopping)
    {
        using (timer)
        {
            try
            {
                while (await timer.WaitForNextTickAsync(stopping).ConfigureAwait(false))
                {
                    try
                    {
                        await cache.CompactAsync(stopping).ConfigureAwait(false);
                    }
                    catch (Exception error) when (!stopping.IsCancellationRequested)
                    {
                        Report(onError, cache.Name, error);
                    }
                }
            }
            catch (Exception) when (stopping.IsCancellationRequested)
            {
                // Shutdown: whatever a cancelled sweep threw is expected, and nobody is left to act on it.
            }
        }
    }

    private static void Report(Action<string, Exception>? onError, string cacheName, Exception error)
    {
        try
        {
            onError?.Invoke(cacheName, error);
        }
        catch (Exception ex) when (ex is not (OutOfMemoryException or InsufficientExecutionStackException))
        {
            // Deliberately ignored: a failing handler must not end the sweeping, and there is nowhere else to report it.
        }
    }
}
