using System.Text;

namespace Semdis.Storage.DynamoDb.Constants;

/// <summary>Constants of the Semdis.Storage.DynamoDb package: defaults, limits, attribute names, expressions and messages.</summary>
internal static class DynamoDbConstants
{
    /// <summary>The diagnostic id of the experimental types, the same as in Semdis.Abstractions.</summary>
    internal const string ExperimentalId = "SEMDIS001";

    /// <summary>Default option values.</summary>
    internal static class Defaults
    {
        /// <summary>The table that holds every cache when none is set.</summary>
        internal const string TableName = "semdis";

        /// <summary>Whether the store creates a missing table on first use.</summary>
        internal const bool CreateTable = true;

        /// <summary>Whether the store uses a global table whose replicas are only eventually consistent.</summary>
        internal const bool AllowEventuallyConsistentReplicas = false;
    }

    /// <summary>Limits of DynamoDB and of this provider.</summary>
    internal static class Limits
    {
        /// <summary>The largest item DynamoDB keeps, in bytes (400 KB), attribute names included.</summary>
        internal const int MaxItemBytes = 400 * 1024;

        /// <summary>The most bytes a number takes in an item. Counted for every number, so a size is never estimated too low.</summary>
        internal const int MaxNumberBytes = 21;

        /// <summary>The bytes a list takes besides its elements.</summary>
        internal const int ListBytes = 3;

        /// <summary>The bytes each element of a list takes besides its value.</summary>
        internal const int ListElementBytes = 1;

        /// <summary>The most delete requests one call of the store has in flight.</summary>
        internal const int DeleteParallelism = 16;

        /// <summary>How often the store looks at a table that is not ready yet before it gives up.</summary>
        internal const int TableChecks = 600;

        /// <summary>The time between two looks at a table that is not ready yet, in milliseconds.</summary>
        internal const int TableCheckDelayMilliseconds = 500;
    }

    /// <summary>
    /// The items of the table. The partition key is a hash of the cache name, a separator and the scope fingerprint. The hash has one
    /// length and only hex digits, so no cache name can reach into the partitions of another.
    /// </summary>
    internal static class Items
    {
        /// <summary>Between the cache hash and the scope fingerprint in the partition key.</summary>
        internal const char CacheSeparator = '|';

        /// <summary>The sort key of the scope state.</summary>
        internal const string StateSortKey = "s";

        /// <summary>The start of the sort key of a record; the exact-match key follows.</summary>
        internal const string RecordPrefix = "r#";

        /// <summary>The format of an entry id.</summary>
        internal const string EntryIdFormat = "N";
    }

    /// <summary>Attribute names. Short, because DynamoDB counts them in the size of every item.</summary>
    internal static class Attributes
    {
        /// <summary>The partition key.</summary>
        internal const string PartitionKey = "pk";

        /// <summary>The sort key.</summary>
        internal const string SortKey = "sk";

        /// <summary>The scope version: of a state, or the one a record was written under.</summary>
        internal const string Version = "v";

        /// <summary>The text of a scope state.</summary>
        internal const string Data = "d";

        /// <summary>The entry id of a record.</summary>
        internal const string EntryId = "id";

        /// <summary>The question of a record.</summary>
        internal const string Question = "q";

        /// <summary>The answer of a record.</summary>
        internal const string Response = "r";

        /// <summary>The sources of the answer of a record. Left out when it has none.</summary>
        internal const string Sources = "src";

        /// <summary>The tags of a record. Left out when it has none.</summary>
        internal const string Tags = "t";

        /// <summary>The vector of a record, as little-endian 32-bit floats.</summary>
        internal const string Embedding = "e";

        /// <summary>When a record expires. Not a DynamoDB time to live attribute.</summary>
        internal const string ExpiresAt = "x";

        /// <summary>The fingerprint of a record's tenant.</summary>
        internal const string Tenant = "tn";

        /// <summary>The other facts of a record. Left out when it has none.</summary>
        internal const string Details = "dt";
    }

    /// <summary>Expressions and their placeholders. Every attribute is named by a placeholder, so no reserved word matters.</summary>
    internal static class Expressions
    {
        internal const string PartitionKeyName = "#p";
        internal const string SortKeyName = "#s";
        internal const string VersionName = "#v";
        internal const string EntryIdName = "#i";
        internal const string TagsName = "#t";
        internal const string ExpiresAtName = "#x";
        internal const string TenantName = "#n";
        internal const string DetailsName = "#d";
        internal const string PartitionKeyValue = ":p";
        internal const string SortKeyValue = ":s";
        internal const string VersionValue = ":v";
        internal const string EntryIdValue = ":i";

        /// <summary>True when there is no item under the key.</summary>
        internal const string NoItem = "attribute_not_exists(#p)";

        /// <summary>True when the stored version is the given one.</summary>
        internal const string SameVersion = "#v = :v";

        /// <summary>True when the record still has the entry id.</summary>
        internal const string SameEntryId = "#i = :i";

        /// <summary>The records of one partition.</summary>
        internal const string RecordsOfPartition = "#p = :p AND begins_with(#s, :s)";

        /// <summary>The records of every partition of one cache.</summary>
        internal const string RecordsOfCache = "begins_with(#p, :p) AND begins_with(#s, :s)";

        /// <summary>A record without its content.</summary>
        internal const string WithoutContent = "#p, #s, #i, #v, #t, #x, #n, #d";
    }

    /// <summary>Exception messages.</summary>
    internal static class Messages
    {
        /// <summary>The cache has no name.</summary>
        internal const string NoCacheName = "The cache name is empty.";

        /// <summary>The options name no table.</summary>
        internal const string NoTableName = "The table name is empty.";

        /// <summary>The table is missing and the store may not create it. {0} is the table name.</summary>
        internal static readonly CompositeFormat TableMissing = CompositeFormat.Parse("The DynamoDB table '{0}' does not exist. Create it with the partition key 'pk' (string) and the sort key 'sk' (string), or set CreateTable to true.");

        /// <summary>The table has other keys. {0} is the table name.</summary>
        internal static readonly CompositeFormat WrongKeys = CompositeFormat.Parse("The DynamoDB table '{0}' does not have the partition key 'pk' and the sort key 'sk', both strings, so it cannot hold a Semdis cache.");

        /// <summary>The table is a global table that is only eventually consistent. {0} is the table name.</summary>
        internal static readonly CompositeFormat EventuallyConsistentReplicas = CompositeFormat.Parse("The DynamoDB table '{0}' is a global table with multi-Region eventual consistency, so removed answers could be read again. Use a table in one Region or with multi-Region strong consistency, or set AllowEventuallyConsistentReplicas when one Region does all reads and writes.");

        /// <summary>The table did not become ready. {0} is the table name.</summary>
        internal static readonly CompositeFormat TableNotReady = CompositeFormat.Parse("The DynamoDB table '{0}' did not become ready in time.");
    }
}
