using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>
/// Runs the whole conformance kit against PostgreSQL with pgvector. Each test gets a factory on a new schema, so its store starts empty.
/// The size-limit tests are skipped (the store does not report <c>SizeLimits</c>), as are the refusal tests (it keeps tags and expiry, and removes tenants).
/// </summary>
public sealed class PgVectorConformanceTests(PostgresFixture database) : SemdisStoreConformanceTests
{
    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory()
    {
        database.RequireDatabase();
        return new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = database.NewSchema() });
    }
}
