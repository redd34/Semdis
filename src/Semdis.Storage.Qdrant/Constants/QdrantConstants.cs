using System.Text;

namespace Semdis.Storage.Qdrant.Constants;

/// <summary>Constants of the Semdis.Storage.Qdrant package: defaults, limits, names and messages.</summary>
internal static class QdrantConstants
{
    /// <summary>The diagnostic id of the experimental types, the same as in Semdis.Abstractions.</summary>
    internal const string ExperimentalId = "SEMDIS001";

    /// <summary>Default option values.</summary>
    internal static class Defaults
    {
        /// <summary>The start of every collection name when none is set.</summary>
        internal const string CollectionPrefix = "semdis_";

        /// <summary>Whether the store creates its collections and payload indexes on first use.</summary>
        internal const bool CreateCollections = true;
    }

    /// <summary>Limits of the store and of Qdrant.</summary>
    internal static class Limits
    {
        /// <summary>The longest collection name the Qdrant server accepts.</summary>
        internal const int MaxCollectionNameLength = 255;

        /// <summary>The oldest server that applies the update filter of an upsert. An older one would overwrite without a condition.</summary>
        internal static readonly Version MinimumServer = new(1, 16);

        /// <summary>The most points one scroll request returns.</summary>
        internal const uint ScrollPage = 256;

        /// <summary>
        /// The fewest filter conditions strict mode must allow: the base deletes at most 100 records in one request, and each is named
        /// by two conditions.
        /// </summary>
        internal const ulong MinimumFilterConditions = 200;

        /// <summary>The most records one search asks for, so that a reply with their ids stays far under the 4 MB of a gRPC client.</summary>
        internal const uint MaxQueryLimit = 4096;

        /// <summary>
        /// The records whose content is read at once, each with a request of its own: a gRPC client refuses a reply over 4 MB unless
        /// it is set up to take it, and one reply with several large answers would be over that.
        /// </summary>
        internal const int ContentParallelism = 16;

        /// <summary>The number of bytes of a SHA-256 hash that make a point id.</summary>
        internal const int PointIdBytes = 16;

        /// <summary>The vector length of the state collection, whose vectors are never searched.</summary>
        internal const ulong StateDimensions = 1;
    }

    /// <summary>Collection and payload field names.</summary>
    internal static class Names
    {
        /// <summary>
        /// Ends the name of the state collection. It starts with a character a cache name cannot contain, so no cache has the state
        /// collection of another as its record collection.
        /// </summary>
        internal const string StateSuffix = "$state";

        /// <summary>Joins the scope and the key before they are hashed into a point id.</summary>
        internal const char IdSeparator = '\n';

        /// <summary>The format of an entry id in a payload.</summary>
        internal const string EntryIdFormat = "D";

        /// <summary>Ends the number of a server version, as in <c>1.16.0-dev</c>.</summary>
        internal const char VersionSuffixStart = '-';

        /// <summary>The scope fingerprint of a record.</summary>
        internal const string Scope = "scope";

        /// <summary>The exact-match key of a record.</summary>
        internal const string Key = "key";

        /// <summary>The entry id of a record.</summary>
        internal const string EntryId = "entry_id";

        /// <summary>The scope version of a record.</summary>
        internal const string ScopeVersion = "scope_version";

        /// <summary>The expiry of a record.</summary>
        internal const string ExpiresAt = "expires_at";

        /// <summary>The tags of a record.</summary>
        internal const string Tags = "tags";

        /// <summary>The question of a record.</summary>
        internal const string Question = "question";

        /// <summary>The answer of a record.</summary>
        internal const string Response = "response";

        /// <summary>The sources of the answer of a record. Left out when it has none.</summary>
        internal const string Sources = "sources";

        /// <summary>The fingerprint of the tenant of a record.</summary>
        internal const string Tenant = "tenant";

        /// <summary>The other facts of a record. Left out when it has none.</summary>
        internal const string Details = "details";

        /// <summary>The version of a scope state.</summary>
        internal const string StateVersion = "version";

        /// <summary>The text of a scope state.</summary>
        internal const string StateData = "data";

        /// <summary>The id of the write that made a scope state, by which a writer knows its own write.</summary>
        internal const string StateWrite = "write";
    }

    /// <summary>Fixed exception messages.</summary>
    internal static class Messages
    {
        /// <summary>Composite format for a name that cannot be part of a collection name: what is named, the name, the longest length.</summary>
        internal const string InvalidNameFormat = "The {0} '{1}' cannot name a Qdrant collection: use at most {2} ASCII letters, digits, '_' or '-'.";

        /// <summary>The parsed form of <see cref="InvalidNameFormat"/>.</summary>
        internal static readonly CompositeFormat InvalidName = CompositeFormat.Parse(InvalidNameFormat);

        /// <summary>What a cache name is called in <see cref="InvalidNameFormat"/>.</summary>
        internal const string CacheNameSubject = "cache name";

        /// <summary>What a collection prefix is called in <see cref="InvalidNameFormat"/>.</summary>
        internal const string CollectionPrefixSubject = "collection prefix";

        /// <summary>Composite format for a server that is too old or has an unreadable version: its version, the minimum.</summary>
        internal const string ServerTooOldFormat = "The Qdrant server is version '{0}'; the Qdrant store needs {1} or later, which applies the condition of a conditional write.";

        /// <summary>The parsed form of <see cref="ServerTooOldFormat"/>.</summary>
        internal static readonly CompositeFormat ServerTooOld = CompositeFormat.Parse(ServerTooOldFormat);

        /// <summary>What the id of a point is called in <see cref="PointWithoutIdFormat"/>.</summary>
        internal const string PointIdSubject = "id";

        /// <summary>Composite format for a point that cannot be a source: what is missing.</summary>
        internal const string PointWithoutIdFormat = "The point has no '{0}' to use as the id of the source. Read the points with their payload, or check QdrantSourceMapperOptions.IdField.";

        /// <summary>The parsed form of <see cref="PointWithoutIdFormat"/>.</summary>
        internal static readonly CompositeFormat PointWithoutId = CompositeFormat.Parse(PointWithoutIdFormat);

        /// <summary>Composite format for a payload field that is not text or a number: its name, what it holds.</summary>
        internal const string PayloadFieldNotTextFormat = "The payload field '{0}' holds a {1}, not text or a number.";

        /// <summary>The parsed form of <see cref="PayloadFieldNotTextFormat"/>.</summary>
        internal static readonly CompositeFormat PayloadFieldNotText = CompositeFormat.Parse(PayloadFieldNotTextFormat);

        /// <summary>Composite format for a missing collection: its name.</summary>
        internal const string CollectionMissingFormat = "The Qdrant collection '{0}' does not exist. Create it, or set QdrantStoreOptions.CreateCollections.";

        /// <summary>The parsed form of <see cref="CollectionMissingFormat"/>.</summary>
        internal static readonly CompositeFormat CollectionMissing = CompositeFormat.Parse(CollectionMissingFormat);

        /// <summary>Composite format for a collection with other vectors: its name, the length the store needs.</summary>
        internal const string CollectionMismatchFormat =
            "The Qdrant collection '{0}' does not hold one unnamed float32 vector of {1} dimensions with Dot distance. Use another cache name, or delete the collection and its state collection to start again; the store does not migrate data.";

        /// <summary>The parsed form of <see cref="CollectionMismatchFormat"/>.</summary>
        internal static readonly CompositeFormat CollectionMismatch = CompositeFormat.Parse(CollectionMismatchFormat);

        /// <summary>Composite format for a strict mode the store cannot work with: the collection, the two smallest limits.</summary>
        internal const string StrictModeFormat =
            "The strict mode of the Qdrant collection '{0}' stops the store: it must allow exact search, a query limit of at least {1} and at least {2} filter conditions.";

        /// <summary>The parsed form of <see cref="StrictModeFormat"/>.</summary>
        internal static readonly CompositeFormat StrictMode = CompositeFormat.Parse(StrictModeFormat);

        /// <summary>Composite format for a collection that acknowledges writes too early: its name, its two factors.</summary>
        internal const string WeakWritesFormat =
            "The Qdrant collection '{0}' acknowledges a write on {1} of its {2} replicas, so an invalidation can be lost. Set its write consistency factor to its replication factor, or set QdrantStoreOptions.CreateCollections to let the store do it.";

        /// <summary>The parsed form of <see cref="WeakWritesFormat"/>.</summary>
        internal static readonly CompositeFormat WeakWrites = CompositeFormat.Parse(WeakWritesFormat);

        /// <summary>Composite format for a replicated collection: its name, its replication factor.</summary>
        internal const string ReplicatedFormat =
            "The Qdrant collection '{0}' has {1} replicas. While they disagree Qdrant can report a scope state as missing, so a removed answer could be read. Use a replication factor of 1, or set QdrantStoreOptions.AllowReplication to accept that.";

        /// <summary>The parsed form of <see cref="ReplicatedFormat"/>.</summary>
        internal static readonly CompositeFormat Replicated = CompositeFormat.Parse(ReplicatedFormat);

        /// <summary>Composite format for a write the server did not report as applied: the status.</summary>
        internal const string WriteNotAppliedFormat = "Qdrant did not report the write as applied (status {0}).";

        /// <summary>The parsed form of <see cref="WriteNotAppliedFormat"/>.</summary>
        internal static readonly CompositeFormat WriteNotApplied = CompositeFormat.Parse(WriteNotAppliedFormat);
    }
}
