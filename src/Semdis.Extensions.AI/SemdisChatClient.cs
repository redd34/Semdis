using Microsoft.Extensions.AI;
using Semdis.Abstractions.Interfaces;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Runtime;
using Semdis.Extensions.AI.Telemetry;

namespace Semdis.Extensions.AI;

/// <summary>
/// An <see cref="IChatClient"/> decorator that measures a semantic cache against live chat traffic. In <see cref="SemdisChatMode.Observe"/> (the default) it never changes what the caller gets:
/// the inner client is called exactly once per request, its response is returned as the same instance and its exceptions propagate unchanged.
/// In <see cref="SemdisChatMode.Serve"/>, which the owner of the application opts in to, a cache hit is returned instead of calling the inner client; every other path still calls it exactly once.
/// </summary>
/// <remarks>
/// <para>Place it after any middleware that changes messages or options (for example one that sets the temperature) and before function invocation, because tool calls bypass the cache:
/// <c>UseOpenTelemetry</c>, then <c>UseSemdis</c>, then logging, then the provider. Do not stack it with <c>UseDistributedCache</c>.</para>
/// <para>The instance holds no per-request state, so it is safe as a singleton. It never disposes the cache or the embedder.</para>
/// <para>For streaming calls, preparation and the cache probe start when the first update is requested (the first <c>MoveNextAsync</c>).</para>
/// </remarks>
public class SemdisChatClient : DelegatingChatClient
{
    private readonly ChatRuntime _runtime;
    private readonly IChatModeHandler _bypass;
    private readonly IChatModeHandler _observe;
    private readonly IChatModeHandler _serve;

    /// <summary>Initializes a new instance of the <see cref="SemdisChatClient"/> class.</summary>
    /// <param name="innerClient">The client to wrap. It is disposed with this client.</param>
    /// <param name="cache">The cache to measure. It is never disposed by this client.</param>
    /// <param name="dependencies">The replaceable parts.</param>
    /// <exception cref="Microsoft.Extensions.Options.OptionsValidationException">The initial options are invalid.</exception>
    public SemdisChatClient(IChatClient innerClient, ISemdisCache cache, SemdisChatDependencies dependencies)
        : base(innerClient)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(dependencies);
        _runtime = new ChatRuntime(innerClient, cache, dependencies);
        _bypass = new BypassChatHandler(_runtime);
        _observe = new ObserveChatHandler(_runtime);
        _serve = new ServeChatHandler(_runtime);
        SemdisChatTelemetry.Register(this);
    }

    internal string CacheName => _runtime.CacheName;

    internal SemdisChatMode CurrentMode => _runtime.Settings.Mode;

    /// <inheritdoc/>
    public override Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Handler().GetResponseAsync(messages, options, cancellationToken);

    /// <inheritdoc/>
    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Handler().GetStreamingResponseAsync(messages, options, cancellationToken);

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SemdisChatTelemetry.Unregister(this);
            _runtime.Dispose();
        }

        base.Dispose(disposing);
    }

    private IChatModeHandler Handler() => _runtime.Settings.Mode switch
    {
        SemdisChatMode.Observe => _observe,
        SemdisChatMode.Serve => _serve,
        _ => _bypass,
    };
}
