using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Semdis.Abstractions.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The singleton-safe state of one chat client: dependencies, the settings snapshot, the shared preparation and all telemetry. It holds no per-request state.</summary>
public interface IChatRuntime : IDisposable
{
    /// <summary>Gets the inner client.</summary>
    IChatClient Inner { get; }

    /// <summary>Gets the cache being measured.</summary>
    ISemdisCache Cache { get; }

    /// <summary>Gets the cache's engine, or <see langword="null"/> when the cache does not expose its stages.</summary>
    ISemdisCacheEngine? Engine { get; }

    /// <summary>Gets the replaceable parts.</summary>
    SemdisChatDependencies Dependencies { get; }

    /// <summary>Gets the time provider that drives deadlines and durations.</summary>
    TimeProvider TimeProvider { get; }

    /// <summary>Gets the throttle of repeated warning logs.</summary>
    ILogThrottle Throttle { get; }

    /// <summary>Gets the logger.</summary>
    ILogger Log { get; }

    /// <summary>Gets the cache name.</summary>
    string CacheName { get; }

    /// <summary>Gets the cache name as a metric tag.</summary>
    KeyValuePair<string, object?> CacheTag { get; }

    /// <summary>Gets the outcome observers.</summary>
    IReadOnlyList<ISemdisChatObserver> Observers { get; }

    /// <summary>Gets the settings snapshot in force. A request keeps the snapshot it read.</summary>
    ChatRuntimeSettings Settings { get; }

    /// <summary>Gets the inner client's metadata, resolved once.</summary>
    /// <returns>The metadata, or <see langword="null"/> when the inner client reports none.</returns>
    ChatClientMetadata? GetMetadata();

    /// <summary>Builds the shared, synchronous preparation of a request: view, eligibility, provider identity and fingerprint. No I/O, never throws.</summary>
    /// <param name="messages">The messages.</param>
    /// <param name="options">The chat options, if any.</param>
    /// <param name="streaming">Whether this is a streaming call.</param>
    /// <param name="settings">The settings snapshot in force.</param>
    /// <returns>The prepared request.</returns>
    PreparedChatRequest Prepare(IReadOnlyList<ChatMessage> messages, ChatOptions? options, bool streaming, ChatRuntimeSettings settings);

    /// <summary>Starts the activity of a request, if anything listens. The ambient activity is left unchanged.</summary>
    /// <param name="prepared">The prepared request, which receives the activity.</param>
    /// <returns>The activity, or <see langword="null"/> when nothing listens.</returns>
    Activity? StartActivity(PreparedChatRequest prepared);

    /// <summary>Starts a child activity of the request's activity.</summary>
    /// <param name="prepared">The prepared request.</param>
    /// <param name="name">The activity name.</param>
    /// <returns>The child, or <see langword="null"/> when the request has no activity.</returns>
    Activity? StartChild(PreparedChatRequest prepared, string name);

    /// <summary>Records a cache-side fallback: metric, activity event and a throttled warning. Never throws.</summary>
    /// <param name="prepared">The prepared request.</param>
    /// <param name="stage">The stage that fell back.</param>
    /// <param name="reason">Why it fell back.</param>
    /// <param name="exception">The exception, if any.</param>
    /// <param name="timeout">The deadline of the stage.</param>
    /// <param name="elapsed">How long a slow synchronous stage took, if that is why it fell back.</param>
    void RecordFallback(PreparedChatRequest prepared, string stage, string reason, Exception? exception, TimeSpan timeout, TimeSpan? elapsed = null);

    /// <summary>Publishes one outcome to metrics, the activity, logs and observers. Every sink is guarded: nothing here throws into the caller.</summary>
    /// <param name="prepared">The prepared request.</param>
    /// <param name="outcome">The outcome.</param>
    /// <param name="providerError">The provider exception, if any.</param>
    void Publish(PreparedChatRequest prepared, ChatCacheOutcome outcome, Exception? providerError);
}
