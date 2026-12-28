using System.Text;

namespace Semdis.Storage.MongoDb.Constants;

/// <summary>Constants of the Semdis.Storage.MongoDb package: names, limits and messages.</summary>
internal static class MongoDbConstants
{
    /// <summary>Diagnostic ids.</summary>
    internal static class Diagnostics
    {
        /// <summary>The id of the experimental types, the same as in Semdis.Abstractions.</summary>
        internal const string ExperimentalId = "SEMDIS001";
    }

    /// <summary>Limits of MongoDB and of the store.</summary>
    internal static class Limits
    {
        /// <summary>The largest BSON document the server stores, in bytes.</summary>
        internal const int MaxDocumentBytes = 16 * 1024 * 1024;

        /// <summary>The longest namespace (database, dot, collection), in bytes. This is the limit of a sharded collection, the lower one.</summary>
        internal const int MaxNamespaceBytes = 235;

        /// <summary>The most tries of one record write that keeps meeting a duplicate key.</summary>
        internal const int MaxWriteAttempts = 100;

        /// <summary>How long the server may take over a linearizable state read before it fails.</summary>
        internal static readonly TimeSpan StateReadMaxTime = TimeSpan.FromSeconds(10);

        /// <summary>The same for a linearizable listing, over all its batches. It is longer, as a listing reads many records.</summary>
        internal static readonly TimeSpan ListingMaxTime = TimeSpan.FromSeconds(60);
    }

    /// <summary>
    /// Collection names. Neither prefix is the start of the other, so no cache name can make one cache's records meet another
    /// cache's states.
    /// </summary>
    internal static class Names
    {
        /// <summary>The start of the name of a cache's records collection.</summary>
        internal const string RecordsPrefix = "semdis_records_";

        /// <summary>The start of the name of a cache's states collection.</summary>
        internal const string StatesPrefix = "semdis_state_";

        /// <summary>The character between a database name and a collection name.</summary>
        internal const char NamespaceSeparator = '.';

        /// <summary>The character between the scope and the key in a record's id. A scope fingerprint and a key are hex text.</summary>
        internal const char IdSeparator = '|';

        /// <summary>Characters a collection name cannot hold.</summary>
        internal const string Forbidden = "$\0";

        /// <summary>Text the server keeps for itself: it refuses writes to a collection whose name holds it.</summary>
        internal const string SystemMarker = ".system.";

        /// <summary>The database that is never replicated.</summary>
        internal const string LocalDatabase = "local";

        /// <summary>The name of the index on the document id, which every collection has.</summary>
        internal const string IdIndex = "_id_";
    }

    /// <summary>Names in the commands and replies of the server.</summary>
    internal static class Server
    {
        /// <summary>The command that tells what kind of server answers.</summary>
        internal const string Hello = "hello";

        /// <summary>Set by a member of a replica set.</summary>
        internal const string SetName = "setName";

        /// <summary>Set by a router of a sharded cluster, to <see cref="RouterMessage"/>.</summary>
        internal const string Message = "msg";

        /// <summary>The value of <see cref="Message"/> on a router.</summary>
        internal const string RouterMessage = "isdbgrid";

        /// <summary>Set by a server started for a replica set that is not set up yet.</summary>
        internal const string UninitiatedMember = "isreplicaset";

        /// <summary>Whether the server takes writes.</summary>
        internal const string WritablePrimary = "isWritablePrimary";

        /// <summary>The name of a collection or an index.</summary>
        internal const string Name = "name";

        /// <summary>The options of a collection.</summary>
        internal const string Options = "options";

        /// <summary>The option of a capped collection.</summary>
        internal const string Capped = "capped";

        /// <summary>The time to live of an index, or of a clustered collection.</summary>
        internal const string ExpireAfterSeconds = "expireAfterSeconds";

        /// <summary>The command that describes a collection.</summary>
        internal const string CollectionStats = "collStats";

        /// <summary>Whether a collection is sharded, in the reply of a router to <see cref="CollectionStats"/>.</summary>
        internal const string Sharded = "sharded";

        /// <summary>The option of a unique index.</summary>
        internal const string Unique = "unique";
    }

    /// <summary>Document field names.</summary>
    internal static class Fields
    {
        /// <summary>The document id.</summary>
        internal const string Id = "_id";

        /// <summary>The scope fingerprint of a record.</summary>
        internal const string Scope = "s";

        /// <summary>The exact-match key of a record.</summary>
        internal const string Key = "k";

        /// <summary>The entry id of a record.</summary>
        internal const string EntryId = "e";

        /// <summary>The scope version of a record, and the version of a state.</summary>
        internal const string Version = "v";

        /// <summary>The question.</summary>
        internal const string Question = "q";

        /// <summary>The answer.</summary>
        internal const string Response = "r";

        /// <summary>The sources of the answer. Left out when it has none.</summary>
        internal const string Sources = "src";

        /// <summary>The tags.</summary>
        internal const string Tags = "t";

        /// <summary>The vector, as the bytes of its 32-bit floats.</summary>
        internal const string Embedding = "b";

        /// <summary>The expiry, in microseconds since 1970 UTC.</summary>
        internal const string ExpiresAt = "x";

        /// <summary>The fingerprint of a record's tenant.</summary>
        internal const string Tenant = "tn";

        /// <summary>The other facts of a record. Left out when it has none.</summary>
        internal const string Details = "dt";

        /// <summary>The data of a state.</summary>
        internal const string Data = "d";
    }

    /// <summary>Fixed exception messages.</summary>
    internal static class Messages
    {
        /// <summary>Composite format for a cache name that cannot name a collection: the name, the most bytes it may take.</summary>
        internal const string InvalidCacheNameFormat =
            "The cache name '{0}' cannot name a MongoDB collection: use at most {1} bytes of well-formed text without '$', a null character or '.system.'.";

        /// <summary>The parsed form of <see cref="InvalidCacheNameFormat"/>.</summary>
        internal static readonly CompositeFormat InvalidCacheName = CompositeFormat.Parse(InvalidCacheNameFormat);

        /// <summary>Message for the database that is never replicated.</summary>
        internal const string LocalDatabase = "The 'local' database is never replicated, so the store cannot keep its guarantees in it. Use another database.";

        /// <summary>Message for a server of a kind the store does not know.</summary>
        internal const string UnknownTopology =
            "The MongoDB server is neither a standalone, a replica set member nor a sharded cluster router, so the store cannot tell which reads are safe. Check that the replica set is set up.";

        /// <summary>Composite format for a collection that can lose or refuse documents: its name.</summary>
        internal const string UnsafeCollectionFormat =
            "The collection '{0}' is capped, sharded or has a time-to-live or unique index, so it can lose, duplicate or refuse the store's documents. Remove that setting or use another cache name.";

        /// <summary>The parsed form of <see cref="UnsafeCollectionFormat"/>.</summary>
        internal static readonly CompositeFormat UnsafeCollection = CompositeFormat.Parse(UnsafeCollectionFormat);

        /// <summary>Message for a record write that gave up.</summary>
        internal const string WriteNotCompleted =
            "The record could not be written: every try met a duplicate key, but no newer record is stored. Check that the records collection has no unique index besides _id.";
    }
}
