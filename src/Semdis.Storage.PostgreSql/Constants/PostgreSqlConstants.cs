using System.Text;

namespace Semdis.Storage.PostgreSql.Constants;

/// <summary>Constants of the Semdis.Storage.PostgreSql package: defaults, limits, SQL and messages.</summary>
internal static class PostgreSqlConstants
{
    /// <summary>Default option values.</summary>
    internal static class Defaults
    {
        /// <summary>The schema that holds the tables when none is set.</summary>
        internal const string Schema = "public";

        /// <summary>Whether the store creates the extension, schema, tables and indexes on first use.</summary>
        internal const bool CreateSchema = true;
    }

    /// <summary>Limits that come from PostgreSQL and pgvector.</summary>
    internal static class Limits
    {
        /// <summary>The longest identifier PostgreSQL keeps, in bytes (NAMEDATALEN - 1). Longer names are cut silently, so they are refused.</summary>
        internal const int MaxIdentifierLength = 63;

        /// <summary>The most dimensions a pgvector HNSW index on a <c>vector</c> column accepts. Above it the table has no vector index.</summary>
        internal const int MaxHnswDimensions = 2000;

        /// <summary>Semantic scores this close to 1 are reported as exactly 1, as <c>CacheLookupResult.Similarity</c> promises.</summary>
        internal const float RoundsToOne = 1f - 1e-5f;
    }

    /// <summary>Table and index names. The cache name is put between the prefix and a suffix.</summary>
    internal static class Names
    {
        /// <summary>The prefix of every table and index name.</summary>
        internal const string TablePrefix = "semdis_";

        /// <summary>The suffix of the scope versions table.</summary>
        internal const string VersionsSuffix = "_versions";

        /// <summary>The longest suffix added to the entries table name; it decides the longest cache name.</summary>
        internal const int LongestSuffixLength = 9;

        /// <summary>The character that quotes an identifier.</summary>
        internal const char Quote = '"';

        /// <summary>The separator between a schema and a table name.</summary>
        internal const char Dot = '.';

        /// <summary>The separator between the exact-match mode and the storage key in the hashed exact-match key.</summary>
        internal const char KeySeparator = ':';
    }

    /// <summary>
    /// The SQL. Identifiers are validated and quoted before they are put into a format; every value is a positional parameter.
    /// Format arguments: {0} the quoted schema, {1} the quoted entries table, {2} the quoted versions table, {3} the bare entries
    /// table name (for index names), {4} the vector dimensions.
    /// </summary>
    internal static class Sql
    {
        /// <summary>Serializes schema creation across processes for the rest of the transaction (the key is arbitrary and fixed).</summary>
        internal const string LockSchema = "SELECT pg_advisory_xact_lock(6004223744205390739)";

        /// <summary>Creates pgvector when it is missing.</summary>
        internal const string CreateExtension = "CREATE EXTENSION IF NOT EXISTS vector";

        /// <summary>Creates the schema when it is missing.</summary>
        internal const string CreateSchema = "CREATE SCHEMA IF NOT EXISTS {0}";

        /// <summary>Creates the entries table. <c>key_hash</c> is the SHA-256 of the exact-match mode and storage key, so long questions fit a btree.</summary>
        internal const string CreateEntries =
            "CREATE TABLE IF NOT EXISTS {1} (id uuid PRIMARY KEY, scope text NOT NULL, key_hash bytea NOT NULL, question text NOT NULL, response text NOT NULL, "
            + "embedding vector({4}) NOT NULL, tags text[] NOT NULL, expires_at timestamptz, created_at timestamptz NOT NULL, UNIQUE (scope, key_hash))";

        /// <summary>Creates the HNSW index. Embeddings are stored at unit length, so inner product orders like cosine.</summary>
        internal const string CreateVectorIndex = "CREATE INDEX IF NOT EXISTS \"{3}_hnsw\" ON {1} USING hnsw (embedding vector_ip_ops)";

        /// <summary>Creates the index used by the delete by tag.</summary>
        internal const string CreateTagIndex = "CREATE INDEX IF NOT EXISTS \"{3}_tags\" ON {1} USING gin (tags)";

        /// <summary>Creates the index used by compaction.</summary>
        internal const string CreateExpiryIndex = "CREATE INDEX IF NOT EXISTS \"{3}_expiry\" ON {1} (expires_at) WHERE expires_at IS NOT NULL";

        /// <summary>Creates the scope versions table. Its rows are never deleted, so a version never goes backwards.</summary>
        internal const string CreateVersions = "CREATE TABLE IF NOT EXISTS {2} (scope text PRIMARY KEY, version bigint NOT NULL)";

        /// <summary>Reads the vector length of the entries table ($1) and whether the versions table ($2) exists; nulls when missing.</summary>
        internal const string ReadSchema =
            "SELECT (SELECT atttypmod FROM pg_attribute WHERE attrelid = to_regclass($1) AND attname = 'embedding' AND NOT attisdropped), to_regclass($2) IS NOT NULL";

        /// <summary>Finds a live entry by scope ($1) and key hash ($2) at time $3.</summary>
        internal const string FindExact =
            "SELECT id, question, response, tags, expires_at FROM {1} WHERE scope = $1 AND key_hash = $2 AND (expires_at IS NULL OR expires_at > $3)";

        /// <summary>Finds the live entry of scope $1 with the largest inner product with the unit vector $2 at time $3, and that product.</summary>
        internal const string FindSimilar =
            "SELECT id, question, response, tags, expires_at, -(embedding <#> $2::vector) FROM {1} "
            + "WHERE scope = $1 AND (expires_at IS NULL OR expires_at > $3) ORDER BY embedding <#> $2::vector LIMIT 1";

        /// <summary>Replaces the row with the same scope and key; returns whether the row is new (xmax is 0 only for a fresh insert).</summary>
        private const string Upsert =
            " ON CONFLICT (scope, key_hash) DO UPDATE SET id = excluded.id, question = excluded.question, response = excluded.response, "
            + "embedding = excluded.embedding, tags = excluded.tags, expires_at = excluded.expires_at, created_at = excluded.created_at RETURNING e.xmax = 0";

        /// <summary>The columns written by a store.</summary>
        private const string InsertInto = "INSERT INTO {1} AS e (id, scope, key_hash, question, response, embedding, tags, expires_at, created_at) ";

        /// <summary>Stores or replaces an entry: $1 id, $2 scope, $3 key hash, $4 question, $5 response, $6 unit vector, $7 tags, $8 expiry, $9 now.</summary>
        internal const string Store = InsertInto + "VALUES ($1, $2, $3, $4, $5, $6::vector, $7, $8, $9)" + Upsert;

        /// <summary>
        /// Like <see cref="Store"/>, but first locks the scope's version row (creating it at 0) and writes only when the version equals $10.
        /// The lock is held to the end of the statement's transaction, so an invalidation of the scope waits for this write or this write waits
        /// for it and then reads its new version. No row returned means a stale scope.
        /// </summary>
        internal const string StoreIfVersion =
            "WITH locked AS (INSERT INTO {2} AS v (scope, version) VALUES ($2, 0) ON CONFLICT (scope) DO UPDATE SET version = v.version RETURNING v.version) "
            + InsertInto + "SELECT $1, $2, $3, $4, $5, $6::vector, $7, $8, $9 FROM locked WHERE locked.version = $10" + Upsert;

        /// <summary>Locks the version row of scope $1 without moving it (creating it at 0).</summary>
        internal const string LockVersion = "INSERT INTO {2} AS v (scope, version) VALUES ($1, 0) ON CONFLICT (scope) DO UPDATE SET version = v.version";

        /// <summary>Locks and raises the version of scope $1 (creating it at 1).</summary>
        internal const string BumpVersion = "INSERT INTO {2} AS v (scope, version) VALUES ($1, 1) ON CONFLICT (scope) DO UPDATE SET version = v.version + 1";

        /// <summary>Reads the version of scope $1; no row means 0.</summary>
        internal const string ReadVersion = "SELECT version FROM {2} WHERE scope = $1";

        /// <summary>Deletes entry $2 of scope $1 and, only when it did, raises the scope's (already locked) version. One row affected means removed.</summary>
        internal const string RemoveEntry =
            "WITH removed AS (DELETE FROM {1} WHERE scope = $1 AND id = $2 RETURNING id) UPDATE {2} AS v SET version = v.version + 1 WHERE v.scope = $1 AND EXISTS (SELECT 1 FROM removed)";

        /// <summary>Deletes every entry of scope $1.</summary>
        internal const string RemoveScope = "DELETE FROM {1} WHERE scope = $1";

        /// <summary>Deletes the entries of scope $1 that carry tag $2.</summary>
        internal const string RemoveByTag = "DELETE FROM {1} WHERE scope = $1 AND tags @> ARRAY[$2::text]";

        /// <summary>Deletes the entries expired at time $1.</summary>
        internal const string Compact = "DELETE FROM {1} WHERE expires_at <= $1";

        /// <summary>Counts the rows and reads the disk size of the entries table $1 with its indexes and TOAST data.</summary>
        internal const string Stats = "SELECT count(*), pg_total_relation_size(to_regclass($1)) FROM {1}";
    }

    /// <summary>Fixed exception messages.</summary>
    internal static class Messages
    {
        /// <summary>Composite format for a name that cannot be a PostgreSQL identifier: what is named, the name, the longest length.</summary>
        internal const string InvalidIdentifierFormat = "The {0} '{1}' cannot name a PostgreSQL table: use 1 to {2} ASCII letters, digits, '_' or '-'.";

        /// <summary>The parsed form of <see cref="InvalidIdentifierFormat"/>.</summary>
        internal static readonly CompositeFormat InvalidIdentifier = CompositeFormat.Parse(InvalidIdentifierFormat);

        /// <summary>What a cache name is called in <see cref="InvalidIdentifierFormat"/>.</summary>
        internal const string CacheNameSubject = "cache name";

        /// <summary>What a schema name is called in <see cref="InvalidIdentifierFormat"/>.</summary>
        internal const string SchemaSubject = "schema";

        /// <summary>Composite format for an entries table whose vector length differs: table, its length, the embedder's length.</summary>
        internal const string DimensionMismatchFormat =
            "Table {0} stores {1}-dimension embeddings, but the cache's embedder makes {2}. Use another cache name, or drop the table and its versions table to start again; the store does not migrate data.";

        /// <summary>The parsed form of <see cref="DimensionMismatchFormat"/>.</summary>
        internal static readonly CompositeFormat DimensionMismatch = CompositeFormat.Parse(DimensionMismatchFormat);

        /// <summary>Composite format for missing tables: entries table, versions table.</summary>
        internal const string TablesMissingFormat =
            "Table {0} or {1} does not exist. Create them with the DDL in docs/extending/storage-providers.md, or set PgVectorStoreOptions.CreateSchema.";

        /// <summary>The parsed form of <see cref="TablesMissingFormat"/>.</summary>
        internal static readonly CompositeFormat TablesMissing = CompositeFormat.Parse(TablesMissingFormat);

        /// <summary>Message for a store call that passes a version token.</summary>
        internal const string StoreCannotReportStaleScope = "StoreAsync cannot report a stale scope. Use TryStoreAsync with ExpectedScopeVersion.";

        /// <summary>Message for a question that normalizes to nothing.</summary>
        internal const string QuestionOnlyWhiteSpace = "The question is only white space.";

        /// <summary>Message for a threshold outside (0, 1].</summary>
        internal const string ThresholdOutOfRange = "The threshold must be greater than 0 and at most 1.";
    }
}
