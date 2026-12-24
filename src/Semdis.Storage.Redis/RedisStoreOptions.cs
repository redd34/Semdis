using System.Diagnostics.CodeAnalysis;
using Semdis.Storage.Redis.Constants;

namespace Semdis.Storage.Redis;

/// <summary>Where a <see cref="RedisStore"/> keeps its keys, and which server settings it accepts. Read when a store is built.</summary>
[Experimental(RedisConstants.ExperimentalId)]
public class RedisStoreOptions
{
    /// <summary>
    /// Gets or sets the start of every key, <c>semdis</c> by default. It may not be empty and may not contain <c>{</c> or <c>}</c>,
    /// which mark the part of a key that a Redis cluster hashes.
    /// </summary>
    public string KeyPrefix { get; set; } = RedisConstants.Defaults.KeyPrefix;

    /// <summary>
    /// Gets or sets a value indicating whether to use a server that can lose data it acknowledged, <see langword="false"/> by default.
    /// The store otherwise requires <c>appendonly yes</c>, <c>appendfsync always</c>, <c>no-appendfsync-on-rewrite no</c> and no
    /// <c>allkeys-*</c> eviction policy, and reads these with <c>CONFIG GET</c>, which needs a connection with <c>allowAdmin=true</c>. It
    /// also requires a server without replicas, because a failover can lose the latest writes. Set it only when a removed answer that
    /// comes back after a crash, a failover or an eviction is acceptable.
    /// </summary>
    public bool AllowDataLoss { get; set; } = RedisConstants.Defaults.AllowDataLoss;
}
