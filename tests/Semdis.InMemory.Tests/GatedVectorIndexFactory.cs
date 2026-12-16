namespace Semdis.InMemory.Tests;

/// <summary>
/// Test double: wraps the default index and runs <see cref="OnScan"/> inside every
/// <see cref="IVectorIndex.TryFindBest"/>, which the store calls while holding the partition's read lock.
/// </summary>
internal sealed class GatedVectorIndexFactory : IVectorIndexFactory
{
    private readonly FlatVectorIndexFactory _inner = new();

    public Action? OnScan { get; set; }

    public IVectorIndex Create(int dimensions) => new GatedIndex(_inner.Create(dimensions), this);

    private sealed class GatedIndex(IVectorIndex inner, GatedVectorIndexFactory owner) : IVectorIndex
    {
        public int Dimensions => inner.Dimensions;

        public int Count => inner.Count;

        public int Add(float[] unitVector) => inner.Add(unitVector);

        public void Replace(int slot, float[] unitVector) => inner.Replace(slot, unitVector);

        public int RemoveAt(int slot) => inner.RemoveAt(slot);

        public void Clear() => inner.Clear();

        public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best)
        {
            owner.OnScan?.Invoke();
            return inner.TryFindBest(query, queryNorm, minScore, expiresAtTimestamps, now, out best);
        }
    }
}
