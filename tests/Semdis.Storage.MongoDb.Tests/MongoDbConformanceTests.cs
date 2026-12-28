using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Storage.MongoDb.Tests;

/// <summary>
/// Runs the whole conformance kit against MongoDB. Each test gets a factory on a new database, so its store starts empty.
/// The size-limit tests are skipped (the store does not report <c>SizeLimits</c>), as are the two refusal tests (it keeps tags and expiry).
/// </summary>
public sealed class MongoDbConformanceTests(MongoDbFixture server) : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new MongoDbStoreFactory(server.NewDatabase());
}

/// <summary>The whole kit again on a replica set, where state reads and removal listings are linearizable.</summary>
public sealed class MongoDbReplicaSetConformanceTests(MongoDbReplicaSetFixture server) : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new MongoDbStoreFactory(server.NewDatabase());
}
