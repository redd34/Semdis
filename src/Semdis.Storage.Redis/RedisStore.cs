using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Semdis.Abstractions.Stores;
using Semdis.Storage.Redis.Constants;
using StackExchange.Redis;

namespace Semdis.Storage.Redis;

/// <summary>
/// A <see cref="SemdisStoreBase"/> on Redis 8. Each scope has a hash with its state, a hash for each record, a set of the record
/// keys and a vector set, all under one hash tag; each cache has a set of its scopes. Every change is one Lua script.
/// </summary>
/// <remarks>
/// <para>
/// The server must keep what it acknowledged, so the store checks its persistence and eviction settings, and that it has no replicas,
/// on first use and refuses a server that can lose data, unless <see cref="RedisStoreOptions.AllowDataLoss"/> is set. Reading the settings needs a connection
/// with <c>allowAdmin=true</c> and the right to run <c>CONFIG GET</c>. Replication is
/// asynchronous, so a failover to a replica can lose an acknowledged invalidation. All this is checked once, and a server knows only
/// the replicas that are connected to it: one that is added later or is disconnected at that moment is not noticed.
/// </para>
/// <para>
/// The semantic search is exact: it scores every vector of the scope inside the server, which blocks the server for that time.
/// Keys never expire in Redis; <c>CompactAsync</c> deletes expired entries. Cancelling a call stops the wait, not a command that
/// was already sent.
/// </para>
/// <para>
/// The cache name may not be empty and may not contain <c>{</c>, <c>}</c> or <c>:</c>. A vector may have at most 65536 dimensions.
/// The state of each scope that was ever written or invalidated, and its name in the list of the cache's scopes, are never removed:
/// memory, <c>CompactAsync</c> and statistics grow with the number of such scopes.
/// </para>
/// <para>
/// A server that is full (<c>maxmemory</c> with <c>noeviction</c>) refuses new and replaced entries but still invalidates and
/// removes. The append-only file needs <c>aof-use-rdb-preamble yes</c>, the default: without it Redis cannot rewrite the file once
/// a vector set exists, so the file only grows. The store does not check this setting.
/// </para>
/// <para>
/// An ACL user needs the connection commands (<c>+@connection</c>), <c>COMMAND INFO</c>, <c>EVAL</c>, <c>HGET</c>, <c>HMGET</c>, <c>HSET</c>, <c>DEL</c>,
/// <c>SADD</c>, <c>SREM</c>, <c>SMEMBERS</c>, <c>SCARD</c>, <c>VADD</c>, <c>VREM</c>, <c>VSIM</c> and <c>VGETATTR</c>, and unless
/// <see cref="RedisStoreOptions.AllowDataLoss"/> is set <c>CONFIG GET</c> and <c>INFO</c>. Its keys match
/// <c>prefix:*</c> and <c>{prefix:*</c>.
/// </para>
/// </remarks>
[Experimental(RedisConstants.ExperimentalId)]
public class RedisStore : SemdisStoreBase
{
    private readonly IConnectionMultiplexer _connection;
    private readonly IDatabase _database;
    private readonly string _cache;
    private readonly RedisKey _scopes;
    private readonly bool _allowDataLoss;

    /// <summary>Initializes a new instance of the <see cref="RedisStore"/> class.</summary>
    /// <param name="connection">The connection. The store does not dispose it.</param>
    /// <param name="context">The cache the store is built for.</param>
    /// <param name="options">The options, or <see langword="null"/> for the defaults.</param>
    /// <exception cref="ArgumentNullException"><paramref name="connection"/> or <paramref name="context"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// The key prefix or the cache name cannot be part of a key, or the embedder has more than 65536 dimensions.
    /// </exception>
    public RedisStore(IConnectionMultiplexer connection, StoreCreationContext context, RedisStoreOptions? options = null)
        : base(context)
    {
        ArgumentNullException.ThrowIfNull(connection);
        options ??= new RedisStoreOptions();
        string prefix = options.KeyPrefix;
        RequireKeyPart(prefix, RedisConstants.Keys.NotInPrefix, RedisConstants.Messages.InvalidKeyPrefix, nameof(options));
        RequireKeyPart(context.CacheName, RedisConstants.Keys.NotInCacheName, RedisConstants.Messages.InvalidCacheName, nameof(context));
        if (context.Embedder.Dimensions > RedisConstants.Limits.MaxDimensions)
        {
            string message = string.Format(
                CultureInfo.InvariantCulture, RedisConstants.Messages.TooManyDimensions, context.Embedder.Dimensions, RedisConstants.Limits.MaxDimensions);
            throw new ArgumentException(message, nameof(context));
        }

        _connection = connection;
        _database = connection.GetDatabase();
        _cache = prefix + RedisConstants.Keys.Separator + context.CacheName;
        _scopes = _cache + RedisConstants.Keys.Scopes;
        _allowDataLoss = options.AllowDataLoss;
    }

    /// <inheritdoc/>
    protected override bool KeepsTenants => true;

    /// <inheritdoc/>
    protected override async ValueTask InitializeAsync(CancellationToken cancellationToken)
    {
        IServer[] primaries = [.. _connection.GetServers().Where(server => !server.IsReplica)];
        if (primaries.Length == 0)
        {
            throw new InvalidOperationException(RedisConstants.Messages.NoPrimary);
        }

        foreach (IServer server in primaries)
        {
            await CheckVectorSetsAsync(server, cancellationToken).ConfigureAwait(false);
            if (!_allowDataLoss)
            {
                await CheckDurabilityAsync(server, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreScopeState?> ReadStateAsync(string scope, CancellationToken cancellationToken)
    {
        RedisValue[] values = await _database.HashGetAsync(Tag(scope) + RedisConstants.Keys.State, RedisConstants.Fields.State, RedisConstants.Commands.Read)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        return values[0].IsNull ? null : new StoreScopeState((long)values[0], values[1].ToString());
    }

    /// <inheritdoc/>
    protected override async ValueTask<bool> TryWriteStateAsync(string scope, StoreScopeState state, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(state);
        RedisResult written = await RunAsync(RedisConstants.Scripts.WriteState, [Tag(scope) + RedisConstants.Keys.State], [state.Version, state.Data], cancellationToken)
            .ConfigureAwait(false);
        return (int)written == 1;
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreRecord?> ReadRecordAsync(string scope, string key, CancellationToken cancellationToken)
    {
        RedisValue[] values = await _database.HashGetAsync(Tag(scope) + RedisConstants.Keys.Record + key, RedisConstants.Fields.All, RedisConstants.Commands.Read)
            .WaitAsync(cancellationToken).ConfigureAwait(false);
        return values[0].IsNull ? null : ToRecord(scope, key, values);
    }

    /// <inheritdoc/>
    protected override async ValueTask<StoreWriteOutcome> WriteRecordAsync(StoreRecord record, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);

        // The scope is registered first, in its own command because the registry is on another node of a cluster: a listing of the
        // whole cache must not miss the record.
        await _database.SetAddAsync(_scopes, record.Scope, RedisConstants.Commands.Read).WaitAsync(cancellationToken).ConfigureAwait(false);
        RedisResult outcome = await RunAsync(
            RedisConstants.Scripts.WriteRecord,
            KeysOf(record),
            [
                record.Key,
                record.EntryId.ToByteArray(),
                record.ScopeVersion,
                record.ExpiresAt,
                WriteTags(record.Tags),
                record.Question,
                record.Response,
                BytesOf(record.Embedding.Span),

                // Always written, so a replaced record keeps nothing of the old one.
                record.Sources ?? string.Empty,
                record.Tenant ?? string.Empty,
                record.Details ?? string.Empty,
            ],
            cancellationToken).ConfigureAwait(false);
        return (StoreWriteOutcome)(int)outcome;
    }

    /// <inheritdoc/>
    protected override async ValueTask DeleteRecordsAsync(IReadOnlyList<StoreRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        await Task.WhenAll(records.Select(record => RunAsync(RedisConstants.Scripts.DeleteRecord, KeysOf(record), [record.Key, record.EntryId.ToByteArray()], cancellationToken)))
            .ConfigureAwait(false);
    }

    /// <inheritdoc/>
    protected override async IAsyncEnumerable<StoreRecord> ListRecordsAsync(string? scope, bool withContent, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // SMEMBERS reads a whole set in one step, so it returns each member once and misses none, which paging with SSCAN does not
        // promise across a server restart.
        IReadOnlyList<string> scopes = scope is null ? await MembersAsync(_scopes, cancellationToken).ConfigureAwait(false) : [scope];
        RedisValue[] fields = withContent ? RedisConstants.Fields.All : RedisConstants.Fields.Head;
        foreach (string each in scopes)
        {
            string tag = Tag(each);
            IReadOnlyList<string> keys = await MembersAsync(tag + RedisConstants.Keys.RecordKeys, cancellationToken).ConfigureAwait(false);
            foreach (string[] batch in keys.Chunk(RedisConstants.Commands.Batch))
            {
                RedisValue[][] values = await Task.WhenAll(batch.Select(key => _database.HashGetAsync(tag + RedisConstants.Keys.Record + key, fields, RedisConstants.Commands.Read)))
                    .WaitAsync(cancellationToken).ConfigureAwait(false);
                for (int i = 0; i < batch.Length; i++)
                {
                    // A record deleted since its key was read is gone.
                    if (!values[i][0].IsNull)
                    {
                        yield return ToRecord(each, batch[i], values[i]);
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    protected override async ValueTask<IReadOnlyList<StoreRecord>> SearchRecordsAsync(
        string scope, ReadOnlyMemory<float> embedding, long minScopeVersion, long now, int limit, CancellationToken cancellationToken)
    {
        string tag = Tag(scope);
        RedisResult result = await RunAsync(
            RedisConstants.Scripts.Search,
            [tag + RedisConstants.Keys.Vectors],
            [tag + RedisConstants.Keys.Record, BytesOf(embedding.Span), limit, minScopeVersion, now],
            cancellationToken).ConfigureAwait(false);

        // Each reply holds the fields of one record, then its exact-match key.
        return [.. ((RedisResult[]?)result ?? []).Select(found =>
        {
            var values = (RedisValue[]?)found ?? [];
            return ToRecord(scope, values[^1].ToString(), values);
        })];
    }

    /// <inheritdoc/>
    protected override async ValueTask<long> CountRecordsAsync(CancellationToken cancellationToken)
    {
        long count = 0;
        IReadOnlyList<string> scopes = await MembersAsync(_scopes, cancellationToken).ConfigureAwait(false);
        foreach (string[] batch in scopes.Chunk(RedisConstants.Commands.Batch))
        {
            long[] lengths = await Task.WhenAll(batch.Select(scope => _database.SetLengthAsync(Tag(scope) + RedisConstants.Keys.RecordKeys, RedisConstants.Commands.Read)))
                .WaitAsync(cancellationToken).ConfigureAwait(false);
            count += lengths.Sum();
        }

        return count;
    }

    private static void RequireKeyPart(string? value, string forbidden, string message, string paramName)
    {
        // An unpaired surrogate is sent as U+FFFD, which would give two names one key.
        if (string.IsNullOrEmpty(value) || value.AsSpan().ContainsAny(forbidden) || !string.Equals(Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(value)), value, StringComparison.Ordinal))
        {
            throw new ArgumentException(message, paramName);
        }
    }

    // Asked with COMMAND INFO, which needs no admin mode, so a server is checked for this also when data loss is allowed.
    private static async Task CheckVectorSetsAsync(IServer server, CancellationToken cancellationToken)
    {
        RedisResult command;
        try
        {
            command = await server.ExecuteAsync(RedisConstants.Server.CommandCommand, RedisConstants.Server.CommandInfo, RedisConstants.Server.VectorCommand)
                .WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is RedisServerException or RedisCommandException)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, RedisConstants.Messages.CannotAsk, server.EndPoint), exception);
        }

        if (command[0].IsNull)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, RedisConstants.Messages.NoVectorSets, server.EndPoint));
        }
    }

    private static async Task CheckDurabilityAsync(IServer server, CancellationToken cancellationToken)
    {
        string cannotCheck = string.Format(CultureInfo.InvariantCulture, RedisConstants.Messages.CannotCheck, server.EndPoint);
        var settings = new List<(string Name, string Value, bool Durable)>();
        try
        {
            foreach ((string name, string required) in RedisConstants.Server.DurableSettings)
            {
                // StackExchange.Redis sends CONFIG only on a connection in admin mode (allowAdmin=true).
                KeyValuePair<string, string>[] reply = await server.ConfigGetAsync(name).WaitAsync(cancellationToken).ConfigureAwait(false);
                string value = reply.Length > 0 ? reply[0].Value : string.Empty;
                settings.Add((name, value, string.Equals(value, required, StringComparison.OrdinalIgnoreCase)));
            }

            Dictionary<string, string> info = await InfoAsync(server, cancellationToken).ConfigureAwait(false);
            if (!info.TryGetValue(RedisConstants.Server.EvictionEntry, out string? policy) || !info.TryGetValue(RedisConstants.Server.ReplicasEntry, out string? replicas))
            {
                throw new InvalidOperationException(cannotCheck);
            }

            settings.Add((RedisConstants.Server.EvictionEntry, policy, !policy.StartsWith(RedisConstants.Server.EvictsAnyKey, StringComparison.OrdinalIgnoreCase)));
            settings.Add((RedisConstants.Server.ReplicasEntry, replicas, string.Equals(replicas, RedisConstants.Server.NoReplicas, StringComparison.Ordinal)));
        }
        catch (Exception exception) when (exception is RedisServerException or RedisCommandException)
        {
            throw new InvalidOperationException(cannotCheck, exception);
        }

        foreach ((string name, string value, bool durable) in settings)
        {
            if (!durable)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, RedisConstants.Messages.CanLoseData, server.EndPoint, name, value));
            }
        }
    }

    private static async Task<Dictionary<string, string>> InfoAsync(IServer server, CancellationToken cancellationToken)
    {
        IGrouping<string, KeyValuePair<string, string>>[] sections = await server.InfoAsync().WaitAsync(cancellationToken).ConfigureAwait(false);
        return sections.SelectMany(section => section).DistinctBy(pair => pair.Key, StringComparer.Ordinal).ToDictionary(StringComparer.Ordinal);
    }

    private static byte[] BytesOf(ReadOnlySpan<float> vector)
    {
        byte[] bytes = new byte[vector.Length * sizeof(float)];
        for (int i = 0; i < vector.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), vector[i]);
        }

        return bytes;
    }

    private static float[] VectorOf(ReadOnlySpan<byte> bytes)
    {
        float[] vector = new float[bytes.Length / sizeof(float)];
        for (int i = 0; i < vector.Length; i++)
        {
            vector[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes[(i * sizeof(float))..]);
        }

        return vector;
    }

    private static byte[] WriteTags(IReadOnlyList<string> tags)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartArray();
            foreach (string tag in tags)
            {
                json.WriteStringValue(tag);
            }

            json.WriteEndArray();
        }

        return buffer.WrittenSpan.ToArray();
    }

    private static string[] ReadTags(RedisValue value)
    {
        using JsonDocument document = JsonDocument.Parse((ReadOnlyMemory<byte>)value);
        return [.. document.RootElement.EnumerateArray().Select(tag => tag.GetString()!)];
    }

    // The values are in the order of Fields.All; a listing without content reads only the first ones, Fields.Head.
    private static StoreRecord ToRecord(string scope, string key, RedisValue[] values)
    {
        bool content = values.Length >= RedisConstants.Fields.All.Length;
        return new StoreRecord(
            scope,
            key,
            new Guid(((ReadOnlyMemory<byte>)values[0]).Span),
            (long)values[1],
            content ? values[6].ToString() : string.Empty,
            content ? values[7].ToString() : string.Empty,
            ReadTags(values[3]),
            content ? VectorOf(((ReadOnlyMemory<byte>)values[8]).Span) : default(ReadOnlyMemory<float>),
            (long)values[2])
        {
            Sources = content ? TextOf(values[9]) : null,
            Tenant = TextOf(values[4]),
            Details = TextOf(values[5]),
        };
    }

    // A text that a record does not have is stored empty.
    private static string? TextOf(RedisValue value) => value.IsNullOrEmpty ? null : value.ToString();

    private string Tag(string scope) => RedisConstants.Keys.TagStart + _cache + RedisConstants.Keys.Separator + scope + RedisConstants.Keys.TagEnd;

    private RedisKey[] KeysOf(StoreRecord record)
    {
        string tag = Tag(record.Scope);
        return [tag + RedisConstants.Keys.Record + record.Key, tag + RedisConstants.Keys.RecordKeys, tag + RedisConstants.Keys.Vectors];
    }

    // The driver takes no token, so a cancelled call is stopped before the script is sent; after that only the wait can be stopped.
    private Task<RedisResult> RunAsync(string script, RedisKey[] keys, RedisValue[] values, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return _database.ScriptEvaluateAsync(script, keys, values, RedisConstants.Commands.Script).WaitAsync(cancellationToken);
    }

    private async Task<IReadOnlyList<string>> MembersAsync(RedisKey set, CancellationToken cancellationToken)
    {
        RedisValue[] members = await _database.SetMembersAsync(set, RedisConstants.Commands.Read).WaitAsync(cancellationToken).ConfigureAwait(false);
        return [.. members.Select(member => member.ToString())];
    }
}
