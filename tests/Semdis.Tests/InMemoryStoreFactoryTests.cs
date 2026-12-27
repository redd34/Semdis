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

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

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
    public async Task Plain_Context_Builds_An_InMemoryStore_With_The_Given_Settings()
    {
        var settings = new StoreSettings(0.8f, ExactMatchMode.Ordinal, null, 3, null, null);

        ISemdisStore store = new InMemoryStoreFactory().Create(Context(settings));

        Assert.IsType<InMemoryStore>(store);
        Assert.Equal(0.8f, store.SimilarityThreshold);
        await store.StoreAsync(s_scope, "Hello", new CachedResponse("a"), s_axis, cancellationToken: Ct);
        Assert.False((await store.FindExactAsync(s_scope, "hello", Ct)).IsHit); // Ordinal: letter case matters
        Assert.True((await store.FindExactAsync(s_scope, "Hello", Ct)).IsHit);
    }

    [Fact]
    public async Task Entry_Limit_And_Time_To_Live_Come_From_The_Settings()
    {
        var time = new CoverageTimeProvider();
        var settings = new StoreSettings(0.9f, ExactMatchMode.Normalized, TimeSpan.FromMinutes(1), 2, null, null);
        ISemdisStore store = new InMemoryStoreFactory().Create(Context(settings, time));

        await store.StoreAsync(s_scope, "q1", new CachedResponse("a"), s_axis, cancellationToken: Ct);
        await store.StoreAsync(s_scope, "q2", new CachedResponse("a"), s_axis, cancellationToken: Ct);
        await store.StoreAsync(s_scope, "q3", new CachedResponse("a"), s_axis, cancellationToken: Ct);
        Assert.Equal(2, (await store.GetStatsAsync(Ct)).EntryCount);

        time.Advance(TimeSpan.FromMinutes(1));
        Assert.False((await store.FindExactAsync(s_scope, "q3", Ct)).IsHit);
    }

    [Fact]
    public async Task Composed_Context_Applies_The_Component_Overrides()
    {
        var normalizer = new CoverageCountingNormalizer();
        var registry = new ComponentRegistry { Normalizer = _ => normalizer };
        var component = new ComponentContext("orders", null, TimeProvider.System, new SemdisCacheOptions()) { Registry = registry };
        var settings = new StoreSettings(0.9f, ExactMatchMode.Normalized, null, null, null, null);
        var context = new ComposedStoreCreationContext("orders", settings, new EmbedderIdentity("fake-8d", 8), null, TimeProvider.System, component);

        ISemdisStore store = new InMemoryStoreFactory().Create(context);
        await store.StoreAsync(s_scope, "q", new CachedResponse("a"), s_axis, cancellationToken: Ct);

        Assert.True(normalizer.Calls > 0);
    }

    [Theory]
    [InlineData("Semdis.InMemory")] // native AOT
    [InlineData("Semdis.InMemory, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null")]
    public void A_Missing_Engine_Is_Reported_However_The_Runtime_Names_It(string fileName)
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => SemdisCache.Create("orders", b => b
            .Configure(o => o.SimilarityThreshold = 0.9f)
            .UseEmbeddingGenerator(new FakeEmbeddingGenerator())
            .UseMatchGuard(_ => throw new FileNotFoundException("Missing.", fileName))));

        Assert.StartsWith("Cache 'orders' uses the in-memory store, but the assembly Semdis.InMemory is not part of this application.", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_File_That_A_Component_Cannot_Find_Is_Not_Reported_As_The_Missing_Engine()
    {
        var missing = new FileNotFoundException("No such file.", "Semdis.InMemory.model.onnx");

        FileNotFoundException ex = Assert.Throws<FileNotFoundException>(() => SemdisCache.Create("orders", b => b
            .Configure(o => o.SimilarityThreshold = 0.9f)
            .UseEmbeddingGenerator(new FakeEmbeddingGenerator())
            .UseMatchGuard(_ => throw missing)));

        Assert.Same(missing, ex);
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
