using Semdis.Abstractions.Interfaces;
using Semdis.InMemory.Indexing;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs the whole conformance kit against the in-memory store with the HNSW index.</summary>
public sealed class HnswIndexConformanceTests : SemdisStoreConformanceTests
{
    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new IndexedStoreFactory(new EagerIndexFactory());

    /// <summary>The kit's scopes are far smaller than the least the options allow, so this starts the graph at the first vector.</summary>
    private sealed class EagerIndexFactory : IVectorIndexFactory
    {
        public IVectorIndex Create(int dimensions) => new HnswVectorIndex(dimensions, new HnswIndexOptions { MinEntries = 1 });
    }
}
