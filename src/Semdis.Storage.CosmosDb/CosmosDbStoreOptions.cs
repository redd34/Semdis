using System.Diagnostics.CodeAnalysis;
using Semdis.Storage.CosmosDb.Constants;

namespace Semdis.Storage.CosmosDb;

/// <summary>Where the Cosmos DB store keeps its containers, whether it creates them, and which consistency it accepts.</summary>
[Experimental(CosmosDbConstants.ExperimentalId)]
public class CosmosDbStoreOptions
{
    /// <summary>
    /// Gets or sets the database that holds the containers. Default <c>semdis</c>. Do not use a database with shared throughput:
    /// Cosmos DB does not support vector search there.
    /// </summary>
    public string DatabaseId { get; set; } = CosmosDbConstants.Defaults.DatabaseId;

    /// <summary>
    /// Gets or sets the start of each container name; the cache name follows it with nothing between them. So in one database no prefix
    /// may be the start of another: <c>app_</c> with cache <c>eu_faq</c> and <c>app_eu_</c> with cache <c>faq</c> share their data.
    /// Default <c>semdis_</c>.
    /// </summary>
    public string ContainerPrefix { get; set; } = CosmosDbConstants.Defaults.ContainerPrefix;

    /// <summary>
    /// Gets or sets a value indicating whether the store creates the database and the container on first use when they are missing.
    /// Set it to <see langword="false"/> when you create them yourself; the store then only checks the container. Default
    /// <see langword="true"/>.
    /// </summary>
    public bool CreateIfNotExists { get; set; } = CosmosDbConstants.Defaults.CreateIfNotExists;

    /// <summary>
    /// Gets or sets a value indicating whether the store accepts reads that can be behind the writes. Default
    /// <see langword="false"/>: the store needs an account with strong consistency, or bounded staleness in one region, and a client
    /// that does not weaken it. With <see langword="true"/> an invalidated answer can be served for a while, and a removal by id can
    /// miss a new entry. It does not allow an account with several write regions.
    /// </summary>
    public bool AllowWeakConsistency { get; set; }
}
