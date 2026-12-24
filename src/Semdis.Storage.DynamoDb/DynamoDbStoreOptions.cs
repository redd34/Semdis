using System.Diagnostics.CodeAnalysis;
using Semdis.Storage.DynamoDb.Constants;

namespace Semdis.Storage.DynamoDb;

/// <summary>Which table the DynamoDB store uses, and whether it creates it.</summary>
[Experimental(DynamoDbConstants.ExperimentalId)]
public class DynamoDbStoreOptions
{
    /// <summary>
    /// Gets or sets the table that holds every cache. It has the partition key <c>pk</c> and the sort key <c>sk</c>, both strings. Do not
    /// give it a time to live attribute, and do not restore it to an older point in time while its caches are in use: a scope state that
    /// goes back can make removed answers readable again. Default <c>semdis</c>.
    /// </summary>
    public string TableName { get; set; } = DynamoDbConstants.Defaults.TableName;

    /// <summary>
    /// Gets or sets a value indicating whether the store creates the table, with on-demand capacity, on first use when it is missing. Set
    /// it to <see langword="false"/> when you create the table yourself; the store then only checks it. Both need
    /// <c>dynamodb:DescribeTable</c>. Default <see langword="true"/>.
    /// </summary>
    public bool CreateTable { get; set; } = DynamoDbConstants.Defaults.CreateTable;

    /// <summary>
    /// Gets or sets a value indicating whether to use a global table with multi-Region eventual consistency, which the store refuses
    /// otherwise. Set it to <see langword="true"/> only when one Region at a time does all reads and writes of the caches. After a
    /// failover to another Region, an invalidation that had not been replicated yet is missing there, and removed answers can be read
    /// again. Default <see langword="false"/>.
    /// </summary>
    public bool AllowEventuallyConsistentReplicas { get; set; } = DynamoDbConstants.Defaults.AllowEventuallyConsistentReplicas;
}
