using System.Text;
using StackExchange.Redis;

namespace Semdis.Storage.Redis.Constants;

/// <summary>Constants of the Semdis.Storage.Redis package: defaults, key names, Lua scripts, server settings and messages.</summary>
internal static class RedisConstants
{
    /// <summary>The diagnostic id of the experimental public types, the same as in the other Semdis packages.</summary>
    internal const string ExperimentalId = "SEMDIS001";

    /// <summary>Limits of the server.</summary>
    internal static class Limits
    {
        /// <summary>The most dimensions a vector of a vector set can have.</summary>
        internal const int MaxDimensions = 65536;
    }

    /// <summary>Default option values.</summary>
    internal static class Defaults
    {
        /// <summary>The start of every key.</summary>
        internal const string KeyPrefix = "semdis";

        /// <summary>Whether a server that can lose acknowledged data is accepted.</summary>
        internal const bool AllowDataLoss = false;
    }

    /// <summary>How the commands are sent.</summary>
    internal static class Commands
    {
        /// <summary>Only the primary is read: a replica can lag behind an invalidation.</summary>
        internal const CommandFlags Read = CommandFlags.DemandMaster;

        /// <summary>
        /// Every script is sent whole (<c>EVAL</c>), never by its hash, so a server whose script cache was flushed or that was
        /// restarted needs nothing loaded again.
        /// </summary>
        internal const CommandFlags Script = CommandFlags.DemandMaster | CommandFlags.NoScriptCache;

        /// <summary>The most commands sent before their replies are awaited.</summary>
        internal const int Batch = 100;
    }

    /// <summary>
    /// Key names. The keys of one scope share the hash tag <c>{prefix:cache:scope}</c>, so a cluster keeps them on one node and a
    /// script can use them together. The registry of a cache's scopes is <c>prefix:cache:scopes</c>.
    /// </summary>
    internal static class Keys
    {
        /// <summary>Opens the hash tag.</summary>
        internal const char TagStart = '{';

        /// <summary>Closes the hash tag.</summary>
        internal const char TagEnd = '}';

        /// <summary>Separates the parts of a key.</summary>
        internal const char Separator = ':';

        /// <summary>The characters a key prefix may not contain.</summary>
        internal const string NotInPrefix = "{}";

        /// <summary>The characters a cache name may not contain, so that the keys of two caches never meet.</summary>
        internal const string NotInCacheName = "{}:";

        /// <summary>The hash with the state of a scope.</summary>
        internal const string State = ":state";

        /// <summary>The start of the hash of one record; the exact-match key follows.</summary>
        internal const string Record = ":r:";

        /// <summary>The set of the exact-match keys of a scope's records, which listings read.</summary>
        internal const string RecordKeys = ":keys";

        /// <summary>The vector set of a scope; its elements are exact-match keys.</summary>
        internal const string Vectors = ":vs";

        /// <summary>The set of a cache's scopes.</summary>
        internal const string Scopes = ":scopes";
    }

    /// <summary>Hash fields. The scripts use the same names.</summary>
    internal static class Fields
    {
        /// <summary>The version of a state.</summary>
        internal const string StateVersion = "v";

        /// <summary>The text of a state.</summary>
        internal const string StateData = "d";

        /// <summary>The members of a record that a listing without content reads: entry id, scope version, expiry, tags, tenant and details.</summary>
        internal static readonly RedisValue[] Head = ["id", "ver", "exp", "tags", "tn", "dt"];

        /// <summary>Every member of a record, in the order of the search script: <see cref="Head"/>, then question, response, vector and sources.</summary>
        internal static readonly RedisValue[] All = [.. Head, "q", "r", "emb", "src"];

        /// <summary>The state fields, version first.</summary>
        internal static readonly RedisValue[] State = [StateVersion, StateData];
    }

    /// <summary>The Lua scripts. Each runs as one step that no other command sees half done.</summary>
    internal static class Scripts
    {
        /// <summary>
        /// Writes a state when the stored version is one less. KEYS: state. ARGV: version, data. Returns 1 when written. It may run
        /// on a full server (<c>allow-oom</c>): an invalidation writes one small hash and must not wait until memory is free.
        /// </summary>
        internal const string WriteState =
            """
            #!lua flags=allow-oom
            if tonumber(redis.call('HGET', KEYS[1], 'v') or '0') ~= tonumber(ARGV[1]) - 1 then
                return 0
            end
            redis.call('HSET', KEYS[1], 'v', ARGV[1], 'd', ARGV[2])
            return 1
            """;

        /// <summary>
        /// Writes a record unless the stored one has a greater scope version. KEYS: record, record keys, vectors. ARGV: exact-match
        /// key, entry id, scope version, expiry, tags, question, response, vector, sources, tenant, details. Returns a <c>StoreWriteOutcome</c> value.
        /// </summary>
        /// <remarks>
        /// <para>
        /// A script is not rolled back, so the first write is one that a full server can refuse: the vector of a new record. For a
        /// vector that exists, that is the <c>SADD</c>, which changes nothing there.
        /// </para>
        /// <para>
        /// An existing vector is removed and added again, because Redis (8.12) does not write a <c>VADD</c> on an existing element
        /// to the AOF or to replicas: after a restart the old vector and attributes would be back. The <c>VADD</c> cannot be refused
        /// after the <c>VREM</c>, since the scope fixes the dimensions and a script that has written is not stopped for memory.
        /// </para>
        /// </remarks>
        internal const string WriteRecord =
            """
            local stored = redis.call('HGET', KEYS[1], 'ver')
            if stored and tonumber(stored) > tonumber(ARGV[3]) then
                return 2
            end
            if redis.call('VGETATTR', KEYS[3], ARGV[1]) then
                redis.call('SADD', KEYS[2], ARGV[1])
                redis.call('VREM', KEYS[3], ARGV[1])
            end
            redis.call('VADD', KEYS[3], 'FP32', ARGV[8], ARGV[1], 'NOQUANT', 'SETATTR', '{"v":' .. ARGV[3] .. ',"x":' .. ARGV[4] .. '}')
            redis.call('HSET', KEYS[1], 'id', ARGV[2], 'ver', ARGV[3], 'exp', ARGV[4], 'tags', ARGV[5], 'q', ARGV[6], 'r', ARGV[7], 'emb', ARGV[8], 'src', ARGV[9], 'tn', ARGV[10], 'dt', ARGV[11])
            redis.call('SADD', KEYS[2], ARGV[1])
            if stored then
                return 1
            end
            return 0
            """;

        /// <summary>Deletes a record that still has the entry id. KEYS: record, record keys, vectors. ARGV: exact-match key, entry id.</summary>
        internal const string DeleteRecord =
            """
            if redis.call('HGET', KEYS[1], 'id') ~= ARGV[2] then
                return 0
            end
            redis.call('VREM', KEYS[3], ARGV[1])
            redis.call('DEL', KEYS[1])
            redis.call('SREM', KEYS[2], ARGV[1])
            return 1
            """;

        /// <summary>
        /// Searches a scope exactly (<c>TRUTH</c>) and reads the records it finds in the same step, so none of them can go in
        /// between. KEYS: vectors. ARGV: the start of the scope's record keys, query vector, limit, least scope version, time now.
        /// The record keys are built here, inside the hash tag of KEYS[1]. Returns for each record its fields in the order of
        /// <see cref="Fields.All"/>, then its exact-match key.
        /// </summary>
        internal const string Search =
            """
            local found = redis.call('VSIM', KEYS[1], 'FP32', ARGV[2], 'TRUTH', 'COUNT', ARGV[3], 'FILTER', '.v >= ' .. ARGV[4] .. ' and .x > ' .. ARGV[5])
            local records = {}
            for _, key in ipairs(found) do
                local record = redis.call('HMGET', ARGV[1] .. key, 'id', 'ver', 'exp', 'tags', 'tn', 'dt', 'q', 'r', 'emb', 'src')
                if record[1] then
                    record[#record + 1] = key
                    records[#records + 1] = record
                end
            end
            return records
            """;
    }

    /// <summary>What the server must be, and how it is asked.</summary>
    internal static class Server
    {
        /// <summary>The command that asks whether a command exists.</summary>
        internal const string CommandCommand = "COMMAND";

        /// <summary>The subcommand of <see cref="CommandCommand"/> that describes one command.</summary>
        internal const string CommandInfo = "INFO";

        /// <summary>The command of vector sets that must exist. Redis has it from version 8.</summary>
        internal const string VectorCommand = "VADD";

        /// <summary>The <c>INFO</c> entry with the eviction policy.</summary>
        internal const string EvictionEntry = "maxmemory_policy";

        /// <summary>The <c>INFO</c> entry with the number of connected replicas.</summary>
        internal const string ReplicasEntry = "connected_slaves";

        /// <summary>The value of <see cref="ReplicasEntry"/> on a server without replicas.</summary>
        internal const string NoReplicas = "0";

        /// <summary>The start of the eviction policies that may evict a key with no expiry.</summary>
        internal const string EvictsAnyKey = "allkeys-";

        /// <summary>The settings a durable server has, and their values.</summary>
        internal static readonly (string Name, string Value)[] DurableSettings =
        [
            ("appendonly", "yes"),
            ("appendfsync", "always"),
            ("no-appendfsync-on-rewrite", "no"),
        ];
    }

    /// <summary>Exception messages.</summary>
    internal static class Messages
    {
        /// <summary>Message for a key prefix that cannot be used.</summary>
        internal const string InvalidKeyPrefix = "The Redis key prefix may not be empty or contain '{' or '}'.";

        /// <summary>Message for a cache name that cannot be part of a key.</summary>
        internal const string InvalidCacheName = "A cache name of the Redis store may not be empty or contain '{', '}' or ':'.";

        /// <summary>Composite format for an embedder with too many dimensions: its dimensions, the most a vector set holds.</summary>
        internal const string TooManyDimensionsFormat = "The embedder has {0} dimensions; the vector sets of the Redis store hold at most {1}.";

        /// <summary>Message for a connection without a primary.</summary>
        internal const string NoPrimary = "The Redis connection has no primary server to check.";

        /// <summary>Composite format for a server without vector sets: endpoint.</summary>
        internal const string NoVectorSetsFormat = "The Redis server {0} has no vector sets (no VADD command); the Redis store needs Redis 8 or later.";

        /// <summary>Composite format for a server that cannot be asked about its commands: endpoint.</summary>
        internal const string CannotAskFormat = "The Redis server {0} cannot be asked whether it has vector sets; allow the command COMMAND INFO.";

        /// <summary>Composite format for a setting that can lose data: endpoint, setting, its value.</summary>
        internal const string CanLoseDataFormat =
            "The Redis server {0} can lose acknowledged data ({1} is '{2}'), so a removed answer could come back. Use appendonly yes, appendfsync always, "
            + "no-appendfsync-on-rewrite no, an eviction policy other than allkeys-* and no replicas, or set RedisStoreOptions.AllowDataLoss.";

        /// <summary>Composite format for a server whose settings cannot be read: endpoint.</summary>
        internal const string CannotCheckFormat =
            "The durability settings of the Redis server {0} cannot be read: connect with allowAdmin=true and allow CONFIG GET and INFO, or check the "
            + "server yourself and set RedisStoreOptions.AllowDataLoss.";

        /// <summary>The parsed form of <see cref="NoVectorSetsFormat"/>.</summary>
        internal static readonly CompositeFormat NoVectorSets = CompositeFormat.Parse(NoVectorSetsFormat);

        /// <summary>The parsed form of <see cref="TooManyDimensionsFormat"/>.</summary>
        internal static readonly CompositeFormat TooManyDimensions = CompositeFormat.Parse(TooManyDimensionsFormat);

        /// <summary>The parsed form of <see cref="CannotAskFormat"/>.</summary>
        internal static readonly CompositeFormat CannotAsk = CompositeFormat.Parse(CannotAskFormat);

        /// <summary>The parsed form of <see cref="CanLoseDataFormat"/>.</summary>
        internal static readonly CompositeFormat CanLoseData = CompositeFormat.Parse(CanLoseDataFormat);

        /// <summary>The parsed form of <see cref="CannotCheckFormat"/>.</summary>
        internal static readonly CompositeFormat CannotCheck = CompositeFormat.Parse(CannotCheckFormat);
    }
}
