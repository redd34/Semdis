using System.Text;

namespace Semdis.Storage.CosmosDb.Constants;

/// <summary>Constants of the Semdis.Storage.CosmosDb package: defaults, limits, document names, queries and messages.</summary>
internal static class CosmosDbConstants
{
    /// <summary>The diagnostic id of the experimental types, the same as in Semdis.Abstractions.</summary>
    internal const string ExperimentalId = "SEMDIS001";

    /// <summary>Default option values.</summary>
    internal static class Defaults
    {
        /// <summary>The database when none is set.</summary>
        internal const string DatabaseId = "semdis";

        /// <summary>The start of each container name when none is set.</summary>
        internal const string ContainerPrefix = "semdis_";

        /// <summary>Whether the store creates the database and the container on first use.</summary>
        internal const bool CreateIfNotExists = true;
    }

    /// <summary>Limits of Cosmos DB and of the store.</summary>
    internal static class Limits
    {
        /// <summary>The most dimensions a vector policy accepts for a search without an index.</summary>
        internal const int MaxDimensions = 4096;

        /// <summary>The longest database or container name.</summary>
        internal const int MaxNameLength = 255;

        /// <summary>The largest item, in bytes.</summary>
        internal const long MaxItemBytes = 2 * 1024 * 1024;

        /// <summary>How often a record write is tried when the record keeps being deleted between its two requests.</summary>
        internal const int MaxWriteAttempts = 10;

        /// <summary>The most records deleted at the same time.</summary>
        internal const int DeleteParallelism = 8;
    }

    /// <summary>
    /// The documents. A container holds the records and the states of one cache, with the scope fingerprint as partition key. A
    /// record's id is its exact-match key, a hex hash, so it never equals the state's id.
    /// </summary>
    internal static class Documents
    {
        /// <summary>The id of the state document of a scope.</summary>
        internal const string StateId = "state";

        /// <summary>The id property.</summary>
        internal const string Id = "id";

        /// <summary>The partition key property.</summary>
        internal const string PartitionKey = "pk";

        /// <summary>The partition key path of the container.</summary>
        internal const string PartitionKeyPath = "/pk";

        /// <summary>The state's version.</summary>
        internal const string Version = "version";

        /// <summary>The state's data.</summary>
        internal const string Data = "data";

        /// <summary>The record's entry id. Only records have it.</summary>
        internal const string EntryId = "entryId";

        /// <summary>The record's scope version.</summary>
        internal const string ScopeVersion = "scopeVersion";

        /// <summary>The record's question.</summary>
        internal const string Question = "question";

        /// <summary>The record's answer.</summary>
        internal const string Response = "response";

        /// <summary>The sources of the record's answer. Left out when it has none.</summary>
        internal const string Sources = "sources";

        /// <summary>The fingerprint of the record's tenant.</summary>
        internal const string Tenant = "tenant";

        /// <summary>The other facts of the record. Left out when it has none.</summary>
        internal const string Details = "details";

        /// <summary>The record's tags.</summary>
        internal const string Tags = "tags";

        /// <summary>The record's vector.</summary>
        internal const string Embedding = "embedding";

        /// <summary>The record's expiry, in microseconds since 1970.</summary>
        internal const string ExpiresAt = "expiresAt";

        /// <summary>The vector's path in the vector policy.</summary>
        internal const string EmbeddingPath = "/embedding";

        /// <summary>The paths left out of the index: nothing filters or sorts on them through it.</summary>
        internal static readonly IReadOnlyList<string> UnindexedPaths = ["/embedding/*", "/question/?", "/response/?", "/sources/?", "/details/?", "/data/?"];

        /// <summary>
        /// The path a conditional batch patches to test its condition. The same batch then replaces or deletes the document, so the
        /// property is never stored.
        /// </summary>
        internal const string GuardPath = "/guard";

        /// <summary>
        /// What is written for -0 in a vector: Cosmos DB returns -0 as 0, but keeps this number, which reads back as a float -0.
        /// </summary>
        internal const string NegativeZero = "-1e-300";

        /// <summary>The property of a query response that holds the results.</summary>
        internal const string QueryResults = "Documents";

        /// <summary>The response header that says more about a status code.</summary>
        internal const string SubStatusHeader = "x-ms-substatus";

        /// <summary>The substatus of a plain status code.</summary>
        internal const string NoSubStatus = "0";
    }

    /// <summary>The queries and patch conditions.</summary>
    internal static class Queries
    {
        /// <summary>Every record, with its content.</summary>
        internal const string ListWithContent = "SELECT * FROM c WHERE IS_DEFINED(c.entryId)";

        /// <summary>Every record, without question, answer and vector.</summary>
        internal const string List = "SELECT c.id, c.pk, c.entryId, c.scopeVersion, c.tags, c.expiresAt, c.tenant, c.details FROM c WHERE IS_DEFINED(c.entryId)";

        /// <summary>The number of records.</summary>
        internal const string Count = "SELECT VALUE COUNT(1) FROM c WHERE IS_DEFINED(c.entryId)";

        /// <summary>The nearest qualifying records. The third argument of <c>VectorDistance</c> makes the search exact.</summary>
        internal const string Search =
            "SELECT TOP @limit * FROM c WHERE IS_DEFINED(c.entryId) AND c.scopeVersion >= @minScopeVersion AND c.expiresAt > @now "
            + "ORDER BY VectorDistance(c.embedding, @embedding, true)";

        /// <summary>The limit parameter of <see cref="Search"/>.</summary>
        internal const string LimitParameter = "@limit";

        /// <summary>The version parameter of <see cref="Search"/>.</summary>
        internal const string MinScopeVersionParameter = "@minScopeVersion";

        /// <summary>The time parameter of <see cref="Search"/>.</summary>
        internal const string NowParameter = "@now";

        /// <summary>The vector parameter of <see cref="Search"/>.</summary>
        internal const string EmbeddingParameter = "@embedding";

        /// <summary>The condition of a state write: the stored version, a number.</summary>
        internal static readonly CompositeFormat HasVersion = CompositeFormat.Parse("FROM c WHERE c.version = {0}");

        /// <summary>The condition of a record write over a stored one: the stored scope version is not greater.</summary>
        internal static readonly CompositeFormat HasNoNewerScopeVersion = CompositeFormat.Parse("FROM c WHERE c.scopeVersion <= {0}");

        /// <summary>The condition of a delete: the entry id, a GUID in its hyphenated form.</summary>
        internal static readonly CompositeFormat HasEntryId = CompositeFormat.Parse("FROM c WHERE c.entryId = '{0:D}'");
    }

    /// <summary>Exception messages.</summary>
    internal static class Messages
    {
        /// <summary>A database or container name Cosmos DB does not take: the name, the longest length.</summary>
        internal static readonly CompositeFormat InvalidName = CompositeFormat.Parse(
            "'{0}' cannot name a Cosmos DB database or container: use 1 to {1} characters without '/', '\\', '?', '#', '%', control characters or unpaired surrogates, and no space at the end.");

        /// <summary>The characters a name must not contain.</summary>
        internal const string ForbiddenNameCharacters = "/\\?#%";

        /// <summary>Too many dimensions: the embedder's, the limit.</summary>
        internal static readonly CompositeFormat TooManyDimensions = CompositeFormat.Parse(
            "The embedder makes {0}-dimension embeddings, but the Cosmos DB store takes at most {1}.");

        /// <summary>An account with several write regions.</summary>
        internal const string MultipleWriteRegions =
            "The Cosmos DB account has several write regions, so two regions can both accept a change of a scope's state and one is lost. The store needs an account with one write region.";

        /// <summary>Reads that can be behind the writes: account level, client level, read strategy, readable regions.</summary>
        internal static readonly CompositeFormat WeakConsistency = CompositeFormat.Parse(
            "Reads can be behind the writes, so an invalidated answer could be served (account consistency {0}, client consistency {1}, read strategy {2}, readable regions {3}). "
            + "Use strong consistency, or bounded staleness with one region, and do not weaken it on the client, or set CosmosDbStoreOptions.AllowWeakConsistency.");

        /// <summary>What stands for a client setting that is not set.</summary>
        internal const string NotSet = "not set";

        /// <summary>A container that is missing and must not be created: database, container.</summary>
        internal static readonly CompositeFormat ContainerMissing = CompositeFormat.Parse(
            "Container '{1}' of database '{0}' does not exist. Create it, or set CosmosDbStoreOptions.CreateIfNotExists.");

        /// <summary>A container the store cannot use: container, dimensions.</summary>
        internal static readonly CompositeFormat UnusableContainer = CompositeFormat.Parse(
            "Container '{0}' cannot hold this cache. It needs the partition key /pk, a float32 cosine vector policy of {1} dimensions on /embedding, "
            + "consistent indexing and no default time to live. Use another cache name, or delete the container; the store does not migrate data.");

        /// <summary>A record write that found the record and then lost it, every time: the number of attempts.</summary>
        internal static readonly CompositeFormat WriteNotApplied = CompositeFormat.Parse(
            "The record was not written: it was deleted between the two requests of the write {0} times in a row.");
    }
}
