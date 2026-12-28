using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Storage.DynamoDb.Tests;

/// <summary>
/// Runs the whole conformance kit against DynamoDB local, every cache in one table. The size-limit tests are skipped (the store does not
/// report <c>SizeLimits</c>), as are the two refusal tests (it keeps tags and expiry).
/// </summary>
public sealed class DynamoDbConformanceTests(DynamoDbFixture database) : SemdisStoreConformanceTests
{
    // One per test, so that no test sees the entries of another in the shared table.
    private readonly string _run = Guid.NewGuid().ToString("N");

    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory()
    {
        database.RequireDatabase();
        return new DynamoDbStoreFactory(database.Client, new DynamoDbStoreOptions { TableName = database.SharedTable });
    }

    protected override string CacheNameFor(int storeNumber) => base.CacheNameFor(storeNumber) + _run;
}
