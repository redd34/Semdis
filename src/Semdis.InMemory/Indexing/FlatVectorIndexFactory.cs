using Semdis.Abstractions.Interfaces;

namespace Semdis.InMemory.Indexing;

/// <summary>Creates <see cref="FlatVectorIndex{TScorer}"/> instances over cosine similarity.</summary>
public class FlatVectorIndexFactory : IVectorIndexFactory
{
    /// <inheritdoc/>
    public IVectorIndex Create(int dimensions) => new FlatVectorIndex<CosineUnitScorer>(dimensions);
}
