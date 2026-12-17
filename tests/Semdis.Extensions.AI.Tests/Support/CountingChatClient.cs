using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>A scripted inner chat client that counts calls and records what it received. No network.</summary>
internal sealed class CountingChatClient : IChatClient
{
    private int _calls;
    private int _disposed;

    public int Calls => Volatile.Read(ref _calls);

    public bool Disposed => Volatile.Read(ref _disposed) != 0;

    public ChatClientMetadata? Metadata { get; set; } = new("test-provider", new Uri("https://api.example.test/v1"), "model-a");

    public Func<int, ChatResponse>? Respond { get; set; }

    public Func<int, IReadOnlyList<ChatResponseUpdate>>? Updates { get; set; }

    public Exception? Throw { get; set; }

    public Func<int, CancellationToken, Task>? BeforeResponse { get; set; }

    public Func<int, ChatResponseUpdate, Task>? AfterUpdate { get; set; }

    public ChatFinishReason? FinishReason { get; set; } = ChatFinishReason.Stop;

    public IEnumerable<ChatMessage>? LastMessages { get; private set; }

    public ChatOptions? LastOptions { get; private set; }

    public CancellationToken LastToken { get; private set; }

    public ChatResponse? LastResponse { get; private set; }

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        int n = Interlocked.Increment(ref _calls);
        LastMessages = messages;
        LastOptions = options;
        LastToken = cancellationToken;
        if (BeforeResponse is { } before)
        {
            await before(n, cancellationToken).ConfigureAwait(false);
        }

        if (Throw is { } ex)
        {
            throw ex;
        }

        ChatResponse response = Respond?.Invoke(n) ?? new ChatResponse(new ChatMessage(ChatRole.Assistant, "answer " + n)) { FinishReason = FinishReason };
        LastResponse = response;
        return response;
    }

    public IAsyncEnumerable<ChatResponseUpdate> FixedStream { get; set; } = null!;

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (FixedStream is { } fixedStream)
        {
            Interlocked.Increment(ref _calls);
            return fixedStream;
        }

        return Stream(messages, options, cancellationToken);
    }

    private async IAsyncEnumerable<ChatResponseUpdate> Stream(IEnumerable<ChatMessage> messages, ChatOptions? options, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        int n = Interlocked.Increment(ref _calls);
        LastMessages = messages;
        LastOptions = options;
        LastToken = cancellationToken;
        if (BeforeResponse is { } before)
        {
            await before(n, cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<ChatResponseUpdate> updates = Updates?.Invoke(n) ?? DefaultUpdates(n);
        foreach (ChatResponseUpdate update in updates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Throw is { } ex && ReferenceEquals(update, updates[^1]))
            {
                throw ex;
            }

            yield return update;
            if (AfterUpdate is { } after)
            {
                await after(n, update).ConfigureAwait(false);
            }
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType == typeof(ChatClientMetadata) ? Metadata : null;

    public void Dispose() => Interlocked.Exchange(ref _disposed, 1);

    public IReadOnlyList<ChatResponseUpdate> DefaultUpdates(int n) =>
    [
        new ChatResponseUpdate(ChatRole.Assistant, "answer "),
        new ChatResponseUpdate(ChatRole.Assistant, n.ToString(System.Globalization.CultureInfo.InvariantCulture)) { FinishReason = FinishReason },
    ];
}
