using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Storage.Redis.Constants;
using StackExchange.Redis;

namespace Semdis.Storage.Redis;

/// <summary>
/// Creates a <see cref="RedisStore"/> for each named cache, all on one <see cref="IConnectionMultiplexer"/>. The factory never
/// disposes the connection. With dependency injection, register an <see cref="IConnectionMultiplexer"/> and select the store with
/// <c>UseStore&lt;RedisStoreFactory&gt;()</c>; the container supplies the connection (and a <see cref="RedisStoreOptions"/>, if one
/// is registered). A cache name may not be empty and may not contain <c>{</c>, <c>}</c> or <c>:</c>; see <see cref="RedisStore"/>
/// for the other limits and what the server must allow.
/// </summary>
/// <param name="connection">The connection the stores use.</param>
/// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
[Experimental(RedisConstants.ExperimentalId)]
public class RedisStoreFactory(IConnectionMultiplexer connection, RedisStoreOptions? options = null) : SemdisStoreFactoryBase
{
    private readonly IConnectionMultiplexer _connection = connection ?? throw new ArgumentNullException(nameof(connection));

    /// <inheritdoc/>
    /// <remarks>No size limits (use time to live and <c>CompactAsync</c>) and no in-memory component overrides.</remarks>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline | StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.Sources | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context) => new RedisStore(_connection, context, options);
}
