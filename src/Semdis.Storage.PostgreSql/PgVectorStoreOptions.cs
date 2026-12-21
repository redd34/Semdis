using Semdis.Storage.PostgreSql.Constants;

namespace Semdis.Storage.PostgreSql;

/// <summary>Where the PostgreSQL store keeps its tables, and whether it creates them.</summary>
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
}
