using Semdis.Abstractions.Stores;
using Semdis.Composition;
using Semdis.InMemory;
using Semdis.Stores;

namespace Semdis.Tests;

/// <summary>The in-memory store factory builds the same store that direct construction builds, and the factory base class guards its contract.</summary>
public sealed class InMemoryStoreFactoryTests
{
    private static readonly CacheScope s_scope = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "role:customer",
        KnowledgeRevision = "kb-1",
        RequestContext = "faq:v1",
        EmbeddingModel = "fake-8d",
        EmbeddingDimensions = 8,
    };

    private static readonly float[] s_axis = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];

    private static StoreCreationContext Context(StoreSettings settings, TimeProvider? time = null) =>
        new("orders", settings, new EmbedderIdentity("fake-8d", 8), Services: null, time ?? TimeProvider.System);

    [Fact]
    public void Factory_Reports_Every_Capability()
    {
        StoreCapabilities all = new InMemoryStoreFactory().Capabilities;

        Assert.Equal(StoreCapabilities.Baseline, all & StoreCapabilities.Baseline);
        Assert.True(all.HasFlag(StoreCapabilities.Tags | StoreCapabilities.TimeToLive | StoreCapabilities.SizeLimits | StoreCapabilities.ComponentOverrides));
    }

    [Fact]
    public void Plain_Context_Builds_An_InMemoryStore_With_The_Given_Settings()
    {
        var settings = new StoreSettings(0.8f, ExactMatchMode.Ordinal, null, 3, null, null);

        ISemdisStore store = new InMemoryStoreFactory().Create(Context(settings));

        Assert.IsType<InMemoryStore>(store);
        Assert.Equal(0.8f, store.SimilarityThreshold);
        store.Store(s_scope, "Hello", new CachedResponse("a"), s_axis);
        Assert.False(store.FindExact(s_scope, "hello").IsHit); // Ordinal: letter case matters
        Assert.True(store.FindExact(s_scope, "Hello").IsHit);
    }

    [Fact]
    public void Entry_Limit_And_Time_To_Live_Come_From_The_Settings()
    {
        var time = new CoverageTimeProvider();
        var settings = new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeSpan.FromMinutes(1), 2, null, null);
        ISemdisStore store = new InMemoryStoreFactory().Create(Context(settings, time));

        store.Store(s_scope, "q1", new CachedResponse("a"), s_axis);
        store.Store(s_scope, "q2", new CachedResponse("a"), s_axis);
        store.Store(s_scope, "q3", new CachedResponse("a"), s_axis);
        Assert.Equal(2, store.Count);

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False(store.FindExact(s_scope, "q3").IsHit);
    }

    [Fact]
    public void Composed_Context_Applies_The_Component_Overrides()
    {
        var normalizer = new CoverageCountingNormalizer();
        var registry = new ComponentRegistry { Normalizer = _ => normalizer };
        var component = new ComponentContext("orders", null, TimeProvider.System, new SemdisCacheOptions()) { Registry = registry };
        var settings = new StoreSettings(0.9f, ExactMatchMode.Normalized, null, null, null, null);
        var context = new ComposedStoreCreationContext("orders", settings, new EmbedderIdentity("fake-8d", 8), null, TimeProvider.System, component);

        ISemdisStore store = new InMemoryStoreFactory().Create(context);
        store.Store(s_scope, "q", new CachedResponse("a"), s_axis);

        Assert.True(normalizer.Calls > 0);
    }

    [Fact]
    public void Factory_Base_Rejects_A_Null_Context()
    {
        Assert.Throws<ArgumentNullException>(() => new InMemoryStoreFactory().Create(null!));
    }

    [Fact]
    public void Factory_Base_Names_The_Cache_When_No_Store_Is_Returned()
    {
        var settings = new StoreSettings(0.9f, ExactMatchMode.Normalized, null, null, null, null);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => new NullStoreFactory().Create(Context(settings)));

        Assert.Contains("orders", ex.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(NullStoreFactory), ex.Message, StringComparison.Ordinal);
    }
}
