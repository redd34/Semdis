namespace Semdis.InMemory;

/// <summary>Creates <see cref="FlatVectorIndex{TScorer}"/> instances over cosine similarity.</summary>
public sealed class FlatVectorIndexFactory : IVectorIndexFactory
{
    /// <inheritdoc/>
    public IVectorIndex Create(int dimensions) => new FlatVectorIndex<CosineUnitScorer>(dimensions);
}
