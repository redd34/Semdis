using Semdis.Abstractions.Indexing;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Composition;
using Semdis.InMemory.Indexing;
using Semdis.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs the whole conformance kit against the in-memory store with the two-step index.</summary>
public sealed class TwoStepIndexConformanceTests : SemdisStoreConformanceTests
{
    public TwoStepIndexConformanceTests() =>
        Assert.SkipUnless(TwoStepVectorIndexFactory.IsHardwareSupported, "This processor always uses the flat scan.");

    public override ISemdisStoreFactory CreateFactory() => new StoreFactory();

    private sealed class StoreFactory : InMemoryStoreFactory
    {
        protected override ISemdisStore CreateStore(StoreCreationContext context)
        {
            var registry = new ComponentRegistry { VectorIndex = _ => new SpreadingIndexFactory() };
            var component = new ComponentContext(context.CacheName, context.Services, context.TimeProvider, new SemdisCacheOptions()) { Registry = registry };
            return base.CreateStore(new ComposedStoreCreationContext(context.CacheName, context.Settings, context.Embedder, context.Services, context.TimeProvider, component));
        }
    }

    private sealed class SpreadingIndexFactory : IVectorIndexFactory
    {
        public IVectorIndex Create(int dimensions) => new SpreadingIndex(dimensions);
    }

    /// <summary>
    /// The kit's vectors are so short that the factory would choose the flat scan. This spreads their values evenly over a length the
    /// index compresses, so both the slice and the rest have some, and starts compressed copies at the first vector.
    /// </summary>
    private sealed class SpreadingIndex : IVectorIndex
    {
        private const int SpreadDimensions = 192;

        private readonly TwoStepVectorIndex _inner;

        public SpreadingIndex(int dimensions)
        {
            Assert.True(TwoStepLayout.TryCreate(SpreadDimensions, null, out TwoStepLayout layout));
            _inner = new TwoStepVectorIndex(layout, minEntries: 1);
            Dimensions = dimensions;
        }

        public int Dimensions { get; }

        public int Count => _inner.Count;

        public int Add(float[] unitVector)
        {
            int slot = _inner.Add(Spread(unitVector));
            Assert.NotEqual(0, _inner.CompressedBlockCount);
            return slot;
        }

        public void Replace(int slot, float[] unitVector) => _inner.Replace(slot, Spread(unitVector));

        public int RemoveAt(int slot) => _inner.RemoveAt(slot);

        public void Clear() => _inner.Clear();

        public bool TryFindBest(ReadOnlySpan<float> query, float queryNorm, float minScore, ReadOnlySpan<long> expiresAtTimestamps, long now, out VectorMatch best) =>
            _inner.TryFindBest(Spread(query), queryNorm, minScore, expiresAtTimestamps, now, out best);

        private static float[] Spread(ReadOnlySpan<float> vector)
        {
            float[] spread = new float[SpreadDimensions];
            for (int i = 0; i < vector.Length; i++)
            {
                spread[i * SpreadDimensions / vector.Length] = vector[i];
            }

            return spread;
        }
    }
}
