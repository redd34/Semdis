using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Storage.Qdrant.Tests;

/// <summary>
/// Runs the whole conformance kit against Qdrant. Each test gets a factory on a new collection prefix, so its store starts empty.
/// The size-limit tests are skipped (the store does not report <c>SizeLimits</c>), as are the two refusal tests (it keeps tags and expiry).
/// </summary>
public sealed class QdrantConformanceTests(QdrantFixture server) : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory()
    {
        server.RequireServer();
        return new QdrantStoreFactory(server.Client, new QdrantStoreOptions { CollectionPrefix = server.NewPrefix() });
    }
}
