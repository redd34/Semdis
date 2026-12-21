using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>The default probe runner, plus signals a test can wait on: when the runner finished, and when the session released the probe's token (so the whole probe task ended).</summary>
internal sealed class SignallingRunner : IChatProbeRunner
{
    private CancellationToken _probeToken;

    public TaskCompletionSource<ChatProbe> Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Gets a value indicating whether the session released the probe's token, which it does only after the probe task ended.</summary>
    public bool Released
    {
        get
        {
            try
            {
                _ = _probeToken.WaitHandle;
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }
    }

    public async Task<ChatProbe> RunAsync(IChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken)
    {
        _probeToken = probeToken;
        ChatProbe probe = await ChatProbeRunner.Default.RunAsync(rt, p, probeToken, callerToken).ConfigureAwait(false);
        Finished.TrySetResult(probe);
        return probe;
    }
}
