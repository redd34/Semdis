using System.Numerics.Tensors;
using System.Reflection;

namespace Semdis.InMemory.Tests;

public sealed class ImmutabilityTests
{
    [Fact]
    public void MutatingTheStoredInputBuffer_DoesNotChangeTheEntry()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        float[] buffer = TestData.ReturnVector;
        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, buffer);
        float[] snapshot = entry.Embedding.ToArray();

        Array.Fill(buffer, 0f);
        buffer[3] = 1f;

        Assert.Equal(snapshot, entry.Embedding.ToArray());
        Assert.True(cache.FindSimilar(scope, TestData.ReturnParaphraseVector).IsHit);
        Assert.False(cache.FindSimilar(scope, buffer).IsHit);
    }

    [Fact]
    public void StoredEmbedding_IsUnitLengthCopyInTheSameDirection()
    {
        InMemoryStore cache = TestData.Cache();
        float[] input = [3f, 4f, 0f, 0f, 0f, 0f, 0f, 0f];

        CacheEntry entry = cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, input);

        Assert.Equal(1f, TensorPrimitives.Norm(entry.Embedding), 6);
        Assert.Equal(0.6f, entry.Embedding[0], 6);
        Assert.Equal(0.8f, entry.Embedding[1], 6);
        Assert.Equal([3f, 4f, 0f, 0f, 0f, 0f, 0f, 0f], input);
    }

    [Fact]
    public void FindSimilar_DoesNotModifyTheQuery()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        float[] query = [.. TestData.ReturnParaphraseVector.Select(x => x * 7f)];
        float[] before = [.. query];

        cache.FindSimilar(scope, query);

        Assert.Equal(before, query);
    }

    [Theory]
    [InlineData(typeof(CacheEntry))]
    [InlineData(typeof(CachedResponse))]
    [InlineData(typeof(CacheLookupResult))]
    public void PublicTypes_ExposeNoSetters(Type type)
    {
        IEnumerable<PropertyInfo> writable = type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true });

        Assert.Empty(writable);
    }

    [Fact]
    public void CacheEntry_HasOnePublicConstructor_ForProviders()
    {
        // Changed by Phase 1.5 (decision D6): providers must be able to construct entries.
        Assert.Single(typeof(CacheEntry).GetConstructors(BindingFlags.Public | BindingFlags.Instance));
    }

    [Fact]
    public void CacheScope_PropertiesAreInitOnly()
    {
        IEnumerable<PropertyInfo> mutable = typeof(CacheScope)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.SetMethod is { IsPublic: true } setter
                && !setter.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(System.Runtime.CompilerServices.IsExternalInit)));

        Assert.Empty(mutable);
    }
}
