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

        /// <summary>Whether semantic lookups may use an HNSW index, which is approximate. Off, they are exact within the scope.</summary>
        internal const bool UseHnswIndex = false;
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

        /// <summary>The oldest pgvector with iterative index scans, without which a filtered HNSW search can run out of candidates. Required with or without the index, so turning it on needs no upgrade.</summary>
        internal const string MinimumPgVector = "0.8.0";

        /// <summary>The most expired rows one compaction statement deletes.</summary>
        internal const int CompactionBatch = 1000;

        /// <summary>The rows one statement of the removal of a tenant goes through, so that no table is too large for the command timeout.</summary>
        internal const int TenantPage = 1000;

        /// <summary>The most times one run tries to add the columns for tenants while other sessions use the table.</summary>
        internal const int AddTenantsTries = 50;

        /// <summary>The time between two of these tries. All of them together take about 5 seconds.</summary>
        internal static readonly TimeSpan AddTenantsDelay = TimeSpan.FromMilliseconds(100);

        /// <summary>How long a store that has no columns for tenants goes on before it looks for them again.</summary>
        internal static readonly TimeSpan TenantsLookInterval = TimeSpan.FromMinutes(1);
    }

    /// <summary>
    /// Table, constraint and index names: the prefix, the cache name, then for every name but the entries table a suffix that starts with
    /// <c>$</c>, a character a cache name cannot contain, so the names of two caches never meet.
    /// </summary>
    internal static class Names
    {
        /// <summary>The line breaks of question text, as the shared normalizer knows them.</summary>
        internal const string LineBreaks = "\n\r\u0085\u2028\u2029";

        /// <summary>The prefix of every table, constraint and index name.</summary>
        internal const string TablePrefix = "semdis_";

        /// <summary>The scope versions table.</summary>
        internal const string VersionsSuffix = "$versions";

        /// <summary>The entries table's primary key.</summary>
        internal const string PrimaryKeySuffix = "$pkey";

        /// <summary>The entries table's unique (scope, key_hash) constraint.</summary>
        internal const string UniqueKeySuffix = "$key";

        /// <summary>The HNSW index.</summary>
        internal const string VectorIndexSuffix = "$hnsw";

        /// <summary>The tag index.</summary>
        internal const string TagIndexSuffix = "$tags";

        /// <summary>The expiry index.</summary>
        internal const string ExpiryIndexSuffix = "$expiry";

        /// <summary>The versions table's primary key, the longest suffix: it decides the longest cache name.</summary>
        internal const string VersionsKeySuffix = "$versions_pkey";

        /// <summary>The character that quotes an identifier.</summary>
        internal const char Quote = '"';

        /// <summary>The separator between a schema and a table name.</summary>
        internal const char Dot = '.';

        /// <summary>The format of the entry id before the sources and before the usage of an entry.</summary>
        internal const string OwnerIdFormat = "N";

        /// <summary>The separator between that id and the text it is for.</summary>
        internal const char OwnerIdSeparator = ':';

        /// <summary>The separator between the exact-match mode and the storage key in the hashed exact-match key.</summary>
        internal const char KeySeparator = ':';
    }

    /// <summary>
    /// The SQL. Identifiers are validated and quoted before they are put into a format; every value is a positional parameter.
    /// Format arguments: {0} the quoted schema, {1} the quoted entries table, {2} the quoted versions table, {3} the bare entries
    /// table name (for index names), {4} the vector dimensions, and, for the columns the table has beyond the first ones, {5} their part
    /// of a column list, {6} their values and {7} their update; {8} reads the sources and the usage, also when there is no column for them.
    /// </summary>
    internal static class Sql
    {
        /// <summary>Serializes schema creation across processes for the rest of the transaction (the key is arbitrary and fixed).</summary>
        internal const string LockSchema = "SELECT pg_advisory_xact_lock(6004223744205390739)";

        /// <summary>Creates pgvector when it is missing.</summary>
        internal const string CreateExtension = "CREATE EXTENSION IF NOT EXISTS vector";

        /// <summary>Creates the schema when it is missing.</summary>
        internal const string CreateSchema = "CREATE SCHEMA IF NOT EXISTS {0}";

        /// <summary>
        /// Creates the entries table when it is missing. <c>key_hash</c> is the SHA-256 of the exact-match mode and storage key, so long questions
        /// fit a btree. The vector and the scope stay in the row, because an exact search reads both for every entry; with the vector alone,
        /// PostgreSQL would make room for it by moving the scope out. MAIN, not PLAIN, so a vector wider than a page still moves out.
        /// The storage is set in the same step that creates the table, so a table that exists, or that another process creates first, is never
        /// altered: that takes an exclusive lock. (CREATE TABLE accepts STORAGE itself only from PostgreSQL 16.)
        /// </summary>
        internal const string CreateEntries =
            "DO $$ BEGIN IF to_regclass('{1}') IS NULL THEN "
            + "CREATE TABLE {1} (id uuid NOT NULL, scope text NOT NULL, key_hash bytea NOT NULL, question text NOT NULL, response text NOT NULL, "
            + "embedding vector({4}) NOT NULL, tags text[] NOT NULL, expires_at timestamptz, created_at timestamptz NOT NULL, sources text, tenant text, usage text, "
            + "CONSTRAINT \"{3}" + Names.PrimaryKeySuffix + "\" PRIMARY KEY (id), CONSTRAINT \"{3}" + Names.UniqueKeySuffix + "\" UNIQUE (scope, key_hash)); "
            + "ALTER TABLE {1} ALTER COLUMN embedding SET STORAGE MAIN, ALTER COLUMN scope SET STORAGE MAIN; "
            + "END IF; END $$";

        /// <summary>
        /// Gives up on the statements after it in the transaction when a lock is not free within 5 seconds: a waiting <c>ALTER TABLE</c> makes every
        /// later query of the table wait behind it.
        /// </summary>
        internal const string LimitLockWait = "SET LOCAL lock_timeout = '5s'";

        /// <summary>
        /// Adds the column for the sources of answers to a table made before there was one. It only changes the catalog. An application version
        /// that does not know the column can go on using the table.
        /// </summary>
        internal const string AddSources = "ALTER TABLE {1} ADD COLUMN IF NOT EXISTS sources text";

        /// <summary>
        /// In a query of a table that had no column for the sources when this store first looked. Another instance may have added it since and saved a
        /// list without an answer, which must not be read as an empty answer. A column that is still missing gives null.
        /// </summary>
        internal const string LateSources = ", CASE WHEN response = '' THEN to_jsonb(e) ->> 'sources' END";

        /// <summary>In the column list of a query or a write: the sources.</summary>
        internal const string SourcesColumn = ", sources";

        /// <summary>In the values of a write: the sources.</summary>
        internal const string SourcesValue = ", $10";

        /// <summary>In the update of a write: the sources.</summary>
        internal const string SourcesUpdate = ", sources = excluded.sources";

        /// <summary>
        /// Adds the columns for the tenant and the token usage to a table made before there were any. Like <see cref="AddSources"/>, it only changes
        /// the catalog.
        /// </summary>
        internal const string AddTenants = "ALTER TABLE {1} ADD COLUMN IF NOT EXISTS tenant text, ADD COLUMN IF NOT EXISTS usage text";

        /// <summary>
        /// Gives up on <see cref="AddTenants"/> at once when another session uses the table, because every query that comes later waits behind a
        /// waiting <c>ALTER TABLE</c>. It is not zero, which would mean no limit; a millisecond is enough for short queries to finish.
        /// <c>SET LOCAL</c> would do the same, but as the first statement of a batch it adds a warning to the log of the server.
        /// </summary>
        internal const string GiveWay = "SELECT set_config('lock_timeout', '1ms', true)";

        /// <summary>In the column list of a write: the tenant and the usage.</summary>
        internal const string TenantColumns = ", tenant, usage";

        /// <summary>In the values of a write: the tenant and the usage.</summary>
        internal const string TenantValues = ", $11, $12";

        /// <summary>In the update of a write: the tenant and the usage.</summary>
        internal const string TenantUpdate = ", tenant = excluded.tenant, usage = excluded.usage";

        /// <summary>In the column list of a query, after the sources: the usage.</summary>
        internal const string UsageColumn = ", usage";

        /// <summary>In place of <see cref="UsageColumn"/> while the table has no column for it.</summary>
        internal const string NoUsage = ", NULL::text";

        /// <summary>Creates the HNSW index. Embeddings are stored at unit length, so inner product orders like cosine.</summary>
        internal const string CreateVectorIndex = "CREATE INDEX IF NOT EXISTS \"{3}" + Names.VectorIndexSuffix + "\" ON {1} USING hnsw (embedding vector_ip_ops)";

        /// <summary>Creates the index used by the delete by tag.</summary>
        internal const string CreateTagIndex = "CREATE INDEX IF NOT EXISTS \"{3}" + Names.TagIndexSuffix + "\" ON {1} USING gin (tags)";

        /// <summary>Creates the index used by compaction.</summary>
        internal const string CreateExpiryIndex = "CREATE INDEX IF NOT EXISTS \"{3}" + Names.ExpiryIndexSuffix + "\" ON {1} (expires_at) WHERE expires_at IS NOT NULL";

        /// <summary>Creates the scope versions table. Its rows are never deleted, so a version never goes backwards.</summary>
        internal const string CreateVersions =
            "CREATE TABLE IF NOT EXISTS {2} (scope text NOT NULL, version bigint NOT NULL, CONSTRAINT \"{3}" + Names.VersionsKeySuffix + "\" PRIMARY KEY (scope))";

        /// <summary>
        /// Reads, without taking any lock: the vector length of the entries table $1 (null unless it is a table), whether the versions table
        /// $2 is a table, how many of the indexes named in $3 exist and are valid, the pgvector version (null when it is not installed), and
        /// whether the entries table has the column for sources and both columns for tenants.
        /// </summary>
        internal const string ReadSchema =
            "SELECT (SELECT a.atttypmod FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid WHERE c.oid = to_regclass($1) AND c.relkind = 'r' AND a.attname = 'embedding' AND NOT a.attisdropped), "
            + "EXISTS (SELECT 1 FROM pg_class WHERE oid = to_regclass($2) AND relkind = 'r'), "
            + "(SELECT count(*) FROM pg_index WHERE indisvalid AND indexrelid IN (SELECT to_regclass(name) FROM unnest($3::text[]) AS name)), "
            + "(SELECT extversion FROM pg_extension WHERE extname = 'vector'), "
            + "EXISTS (SELECT 1 FROM pg_attribute WHERE attrelid = to_regclass($1) AND attname = 'sources' AND NOT attisdropped), "
            + "(SELECT count(*) FROM pg_attribute WHERE attrelid = to_regclass($1) AND attname IN ('tenant', 'usage') AND NOT attisdropped) = 2";

        /// <summary>Turns on pgvector's iterative index scans, in exact distance order, for this transaction only, so a scope filter cannot starve the HNSW search.</summary>
        internal const string IterativeScan = "SELECT set_config('hnsw.iterative_scan', 'strict_order', true)";

        /// <summary>Finds a live entry by scope ($1) and key hash ($2) at time $3.</summary>
        internal const string FindExact =
            "SELECT id, question, response, tags, expires_at{8} FROM {1} AS e WHERE scope = $1 AND key_hash = $2 AND (expires_at IS NULL OR expires_at > $3)";

        /// <summary>The live entries of scope $1 at time $3, with their inner product with the unit vector $2.</summary>
        private const string SelectSimilar =
            "SELECT id, question, response, tags, expires_at, -(embedding <#> $2::vector){8} FROM {1} AS e WHERE scope = $1 AND (expires_at IS NULL OR expires_at > $3) ";

        /// <summary>
        /// Finds the entry with the largest product, exactly. An HNSW index only serves an ascending ORDER BY of the bare distance operator, so
        /// ordering by the negated distance keeps the planner off any such index the table has: do not simplify it.
        /// </summary>
        internal const string FindSimilar = SelectSimilar + "ORDER BY -(embedding <#> $2::vector) DESC LIMIT 1";

        /// <summary>Like <see cref="FindSimilar"/>, but in the form that lets the planner use the HNSW index, which can miss the entry.</summary>
        internal const string FindSimilarHnsw = SelectSimilar + "ORDER BY embedding <#> $2::vector LIMIT 1";

        /// <summary>Like <see cref="FindSimilar"/>, for the first $4 entries.</summary>
        internal const string FindCandidates = SelectSimilar + "ORDER BY -(embedding <#> $2::vector) DESC LIMIT $4";

        /// <summary>Like <see cref="FindSimilarHnsw"/>, for the first $4 entries.</summary>
        internal const string FindCandidatesHnsw = SelectSimilar + "ORDER BY embedding <#> $2::vector LIMIT $4";

        /// <summary>Replaces the row with the same scope and key; returns whether the row is new (xmax is 0 only for a fresh insert).</summary>
        private const string Upsert =
            " ON CONFLICT (scope, key_hash) DO UPDATE SET id = excluded.id, question = excluded.question, response = excluded.response, "
            + "embedding = excluded.embedding, tags = excluded.tags, expires_at = excluded.expires_at, created_at = excluded.created_at{7} RETURNING e.xmax = 0";

        /// <summary>The columns written by a store.</summary>
        private const string InsertInto = "INSERT INTO {1} AS e (id, scope, key_hash, question, response, embedding, tags, expires_at, created_at{5}) ";

        /// <summary>Stores or replaces an entry: $1 id, $2 scope, $3 key hash, $4 question, $5 response, $6 unit vector, $7 tags, $8 expiry, $9 now, $10 sources, $11 tenant and $12 usage. A table without a column for one of the last three leaves that parameter unused.</summary>
        internal const string Store = InsertInto + "VALUES ($1, $2, $3, $4, $5, $6::vector, $7, $8, $9{6})" + Upsert;

        /// <summary>
        /// Like <see cref="Store"/>, but first locks the scope's version row (creating it at 0) and writes only when that version and the one of the tenant
        /// $11 together equal $13. The lock is held to the end of the statement's transaction, so an invalidation of the scope waits for this write
        /// or this write waits for it and then reads its new version. No row returned means a stale scope. Run <see cref="ShareTenant"/> before it in the
        /// same transaction: the version of the tenant is read without a lock on its row, which may not exist.
        /// </summary>
        internal const string StoreIfVersion =
            "WITH locked AS (INSERT INTO {2} AS v (scope, version) VALUES ($2, 0) ON CONFLICT (scope) DO UPDATE SET version = v.version RETURNING v.version) "
            + InsertInto + "SELECT $1, $2, $3, $4, $5, $6::vector, $7, $8, $9{6} FROM locked "
            + "WHERE locked.version + coalesce((SELECT version FROM {2} WHERE scope = $11), 0) = $13" + Upsert;

        /// <summary>Locks the version row of scope $1 without moving it (creating it at 0).</summary>
        internal const string LockVersion = "INSERT INTO {2} AS v (scope, version) VALUES ($1, 0) ON CONFLICT (scope) DO UPDATE SET version = v.version";

        /// <summary>Locks and raises the version of scope $1 (creating it at 1).</summary>
        internal const string BumpVersion = "INSERT INTO {2} AS v (scope, version) VALUES ($1, 1) ON CONFLICT (scope) DO UPDATE SET version = v.version + 1";

        /// <summary>Reads the version of scope $1 plus that of its tenant $2; no row means 0. Both only rise, so the sum is the same only when neither moved.</summary>
        internal const string ReadVersion = "SELECT coalesce(sum(version), 0)::bigint FROM {2} WHERE scope IN ($1, $2)";

        /// <summary>Deletes entry $2 of scope $1 and, only when it did, raises the scope's (already locked) version. One row affected means removed.</summary>
        internal const string RemoveEntry =
            "WITH removed AS (DELETE FROM {1} WHERE scope = $1 AND id = $2 RETURNING id) UPDATE {2} AS v SET version = v.version + 1 WHERE v.scope = $1 AND EXISTS (SELECT 1 FROM removed)";

        /// <summary>Deletes every entry of scope $1.</summary>
        internal const string RemoveScope = "DELETE FROM {1} WHERE scope = $1";

        /// <summary>Deletes the entries of scope $1 that carry tag $2.</summary>
        internal const string RemoveByTag = "DELETE FROM {1} WHERE scope = $1 AND tags @> ARRAY[$2::text]";

        /// <summary>Lets no removal of the tenant with the lock key $1 begin before this transaction ends. Writers do not wait for each other.</summary>
        internal const string ShareTenant = "SELECT pg_advisory_xact_lock_shared($1)";

        /// <summary>Waits for the writers that hold <see cref="ShareTenant"/>, and makes later ones wait until this transaction ends.</summary>
        internal const string LockTenant = "SELECT pg_advisory_xact_lock($1)";

        /// <summary>Raises the version of tenant $1, and returns the largest id in the table, or null when it is empty.</summary>
        internal const string RaiseTenant = BumpVersion + " RETURNING (SELECT id FROM {1} ORDER BY id DESC LIMIT 1)";

        /// <summary>
        /// Goes through the next $4 rows after id $2 and up to id $3. Returns the last id, null when there are no more, and the ids of the rows that belong to
        /// tenant $1 or to nobody. Rows without a tenant are from an application version that did not write it.
        /// </summary>
        internal const string ReadTenantPage =
            "SELECT (array_agg(id ORDER BY id DESC))[1], coalesce(array_agg(id) FILTER (WHERE tenant = $1 OR tenant IS NULL), ARRAY[]::uuid[]) "
            + "FROM (SELECT id, tenant FROM {1} WHERE id > $2 AND id <= $3 ORDER BY id LIMIT $4) AS page";

        /// <summary>Deletes the entries with the ids $1, but skips rows another session has locked: it holds many locks, so it must not wait for one.</summary>
        internal const string RemoveUnlocked = "DELETE FROM {1} WHERE id IN (SELECT id FROM {1} WHERE id = ANY($1) FOR UPDATE SKIP LOCKED)";

        /// <summary>Deletes the entry with id $1, and waits when another session has locked it. It holds no other lock, so it cannot be part of a deadlock.</summary>
        internal const string RemoveById = "DELETE FROM {1} WHERE id = $1";

        /// <summary>
        /// Deletes at most $2 entries expired at time $1, in id order, skipping rows another session has locked, so compactions and
        /// invalidations running together never wait for each other in a cycle.
        /// </summary>
        internal const string Compact =
            "DELETE FROM {1} WHERE id IN (SELECT id FROM {1} WHERE expires_at <= $1 ORDER BY id LIMIT $2 FOR UPDATE SKIP LOCKED)";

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

        /// <summary>Composite format for missing tables or indexes: entries table, versions table.</summary>
        internal const string TablesMissingFormat =
            "Table {0}, table {1}, one of their indexes or the vector extension does not exist or is not valid. Create them with the DDL in docs/extending/storage-providers.md, or set PgVectorStoreOptions.CreateSchema.";

        /// <summary>The parsed form of <see cref="TablesMissingFormat"/>.</summary>
        internal static readonly CompositeFormat TablesMissing = CompositeFormat.Parse(TablesMissingFormat);

        /// <summary>Composite format for a table without the column for sources: entries table, the statement that adds it.</summary>
        internal const string SourcesMissingFormat =
            "The cache saves the sources of answers, but table {0} has no column for them. Run: {1}. Or set PgVectorStoreOptions.CreateSchema.";

        /// <summary>The parsed form of <see cref="SourcesMissingFormat"/>.</summary>
        internal static readonly CompositeFormat SourcesMissing = CompositeFormat.Parse(SourcesMissingFormat);

        /// <summary>Composite format for the removal of a tenant from a table without the columns for it: entries table, the statement that adds them.</summary>
        internal const string TenantsMissingFormat =
            "No entry was removed: table {0} has no columns for the tenant of an entry. Run: {1}. Or set PgVectorStoreOptions.CreateSchema, connect as the owner of the table, and call again when no long query uses it.";

        /// <summary>The parsed form of <see cref="TenantsMissingFormat"/>.</summary>
        internal static readonly CompositeFormat TenantsMissing = CompositeFormat.Parse(TenantsMissingFormat);

        /// <summary>Composite format for a pgvector that is too old: its version, the minimum.</summary>
        internal const string PgVectorTooOldFormat = "The vector extension is version {0}; the PostgreSQL store needs pgvector {1} or later for iterative index scans. Run ALTER EXTENSION vector UPDATE.";

        /// <summary>The parsed form of <see cref="PgVectorTooOldFormat"/>.</summary>
        internal static readonly CompositeFormat PgVectorTooOld = CompositeFormat.Parse(PgVectorTooOldFormat);

        /// <summary>Message for a store call that passes a version token.</summary>
        internal const string StoreCannotReportStaleScope = "StoreAsync cannot report a stale scope. Use TryStoreAsync with ExpectedScopeVersion.";

        /// <summary>Message for a question that normalizes to nothing.</summary>
        internal const string QuestionOnlyWhiteSpace = "The question is only white space.";

        /// <summary>Message for a threshold outside (0, 1].</summary>
        internal const string ThresholdOutOfRange = "The threshold must be greater than 0 and at most 1.";
    }
}
