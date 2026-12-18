using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>A hit verifier a test scripts: accept, reject, throw or hang. It records every candidate it saw.</summary>
internal sealed class ScriptedVerifier : ChatHitVerifierBase
{
    private int _calls;

    public int Calls => Volatile.Read(ref _calls);

    public ChatHitCandidate? Last { get; private set; }

    public Func<ChatHitCandidate, CancellationToken, ValueTask<ChatHitVerdict>> Script { get; set; } = (_, _) => new ValueTask<ChatHitVerdict>(ChatHitVerdict.Accept);

    public static ScriptedVerifier Accepting() => new();

    public static ScriptedVerifier Rejecting(string? code = null) => new() { Script = (_, _) => new ValueTask<ChatHitVerdict>(ChatHitVerdict.Reject(code)) };

    public static ScriptedVerifier Throwing(Exception exception) => new() { Script = (_, _) => throw exception };

    /// <summary>A verifier that never answers. With <paramref name="honorToken"/> it stops when its token is cancelled, otherwise it ignores the token.</summary>
    public static ScriptedVerifier Hanging(bool honorToken) => new()
    {
        Script = async (_, ct) =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, honorToken ? ct : CancellationToken.None).ConfigureAwait(false);
            return ChatHitVerdict.Accept;
        },
    };

    protected override ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _calls);
        Last = candidate;
        return Script(candidate, cancellationToken);
    }
}
