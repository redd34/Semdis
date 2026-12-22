using Semdis.Storage.PostgreSql.Constants;

namespace Semdis.Storage.PostgreSql;

/// <summary>Where the PostgreSQL store keeps its tables, whether it creates them, and how it searches them.</summary>
public class PgVectorStoreOptions
{
    /// <summary>Gets or sets the schema that holds the tables: 1 to 63 ASCII letters, digits, <c>_</c> or <c>-</c>. Default <c>public</c>.</summary>
    public string Schema { get; set; } = PostgreSqlConstants.Defaults.Schema;

    /// <summary>
    /// Gets or sets a value indicating whether the store creates the <c>vector</c> extension, the schema, the tables and the indexes on first
    /// use when they are missing. That needs the privileges to create them. Set it to <see langword="false"/> when you create them yourself
    /// with the documented DDL; the store then only checks that they exist. Default <see langword="true"/>.
    /// </summary>
    public bool CreateSchema { get; set; } = PostgreSqlConstants.Defaults.CreateSchema;

    /// <summary>
    /// Gets or sets a value indicating whether the entries table has an HNSW index that semantic lookups may use. Default
    /// <see langword="false"/>: a lookup compares every entry of its scope, so it always finds the best match, and its time grows with the
    /// scope. Set it to <see langword="true"/> only for very large single scopes, and accept missed matches: the index covers all scopes,
    /// so entries of other scopes that are nearer to the question (such as the same question asked in many scopes) can hide a stored
    /// match. It also slows writes, and does nothing above 2,000 dimensions, which pgvector cannot index.
    /// </summary>
    public bool UseHnswIndex { get; set; } = PostgreSqlConstants.Defaults.UseHnswIndex;
}
