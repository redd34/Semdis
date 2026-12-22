using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

public sealed class SemdisTests
{
    private static readonly SemdisScope s_scope = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "role:customer",
        KnowledgeRevision = "kb-1",
        RequestContext = "faq:v1",
    };

    private static ServiceProvider Build(Action<IServiceCollection> register, IConfiguration? config = null)
    {
        var services = new ServiceCollection();
        register(services);
        _ = config;
        return services.BuildServiceProvider(validateScopes: true);
    }

    [Fact]
    public async Task Named_Caches_Resolve_By_Key_And_Provider_With_Their_Own_Thresholds()
    {
        var generator = new FakeEmbeddingGenerator();
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(generator);
            s.AddSemdis()
             .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromHours(1))
             .AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.92f))
             .AddCache("docs", c => c.Configure(o => o.SimilarityThreshold = 0.5f));
        });

        ISemdisCache faq = sp.GetRequiredKeyedService<ISemdisCache>("faq");
        ISemdisCacheProvider provider = sp.GetRequiredService<ISemdisCacheProvider>();
        Assert.Same(faq, provider.GetCache("faq"));
        Assert.Equal(["faq", "docs"], provider.Names);
        Assert.Equal(0.92f, ((SemdisCache)faq).Store.SimilarityThreshold);
        Assert.Equal(0.5f, ((SemdisCache)provider.GetCache("docs")).Store.SimilarityThreshold);
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ISemdisCache>()); // two caches, none named "default": no silent pick

        ISemdisScopedCache handle = faq.ForScope(s_scope);
        Assert.Same(handle, faq.ForScope(s_scope with { }));
        Assert.NotNull(await handle.SetAsync("How do I return an item", new CachedResponse("Use the portal"), cancellationToken: TestContext.Current.CancellationToken));
        CacheLookupResult hit = await handle.GetAsync("How do I  return an item ", TestContext.Current.CancellationToken);
        Assert.True(hit.IsHit);
        Assert.Equal(CacheMatchKind.Exact, hit.MatchKind);
    }

    [Fact]
    public async Task Exact_Hit_Does_Not_Embed_And_A_Miss_Embeds_Once()
    {
        var generator = new FakeEmbeddingGenerator();
        ISemdisCache cache = SemdisCache.Create(generator, threshold: 0.9f);
        ISemdisScopedCache handle = cache.ForScope(s_scope);
        CancellationToken ct = TestContext.Current.CancellationToken;

        int factoryCalls = 0;
        CachedResponse first = await handle.GetOrCreateAsync("what is the refund policy", 7, (state, _) =>
        {
            factoryCalls += state;
            return new ValueTask<CachedResponse>(new CachedResponse("30 days"));
        }, cancellationToken: ct);
        Assert.Equal("30 days", first.Text);
        Assert.Equal(1, generator.Calls); // full miss embeds exactly once, the vector is reused for the store

        CachedResponse second = await handle.GetOrCreateAsync("what is the refund policy", 7, (_, _) => throw new InvalidOperationException("must not run"), cancellationToken: ct);
        Assert.Equal("30 days", second.Text);
        Assert.Equal(1, generator.Calls); // exact repeat: no embedding
        Assert.Equal(7, factoryCalls);
    }

    [Fact]
    public async Task A_Late_Answer_After_Invalidation_Is_Not_Stored()
    {
        ISemdisCache cache = SemdisCache.Create(new FakeEmbeddingGenerator(), threshold: 0.9f);
        ISemdisScopedCache handle = cache.ForScope(s_scope);
        CancellationToken ct = TestContext.Current.CancellationToken;

        CachedResponse answer = await handle.GetOrCreateAsync("shipping times", 0, async (_, token) =>
        {
            await handle.InvalidateScopeAsync(token); // the scope is invalidated while the answer is being computed
            return new CachedResponse("2 days");
        }, cancellationToken: ct);

        Assert.Equal("2 days", answer.Text);
        Assert.False((await handle.GetAsync("shipping times", ct)).IsHit);
    }

    [Fact]
    public async Task Missing_Threshold_Fails_Startup_Validation_And_Names_The_Cache()
    {
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis().AddCache("faq");
        });

        OptionsValidationException ex = await Assert.ThrowsAsync<OptionsValidationException>(() => sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Contains("faq", ex.Message, StringComparison.Ordinal);
        Assert.Contains("SimilarityThreshold", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Configuration_Layers_Defaults_Then_Cache_Then_Code()
    {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Semdis:Defaults:SimilarityThreshold"] = "0.8",
            ["Semdis:Defaults:Limits:MaxEntries"] = "100",
            ["Semdis:Caches:faq:SimilarityThreshold"] = "0.95",
            ["Semdis:Caches:docs:Embedding:ModelId"] = "docs-model",
        }).Build();

        using ServiceProvider sp = Build(s =>
        {
            s.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>("docs", new FakeEmbeddingGenerator("ignored", reportMetadata: false));
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis(config.GetSection("Semdis"))
             .AddCache("faq")
             .AddCache("docs", c => c.Configure(o =>
             {
                 o.Embedding.Dimensions = 8;
                 o.Limits.MaxEntries = 5; // code wins over the config default
             }))
             .ConfigureDefaults(o => o.TimeToLive = TimeSpan.FromMinutes(5)); // registered last, still applied before per-cache code
        });

        IOptionsMonitor<SemdisCacheOptions> options = sp.GetRequiredService<IOptionsMonitor<SemdisCacheOptions>>();
        Assert.Equal(0.95f, options.Get("faq").SimilarityThreshold);
        Assert.Equal(100, options.Get("faq").Limits.MaxEntries);
        Assert.Equal(0.8f, options.Get("docs").SimilarityThreshold);
        Assert.Equal(5, options.Get("docs").Limits.MaxEntries);
        Assert.Equal(TimeSpan.FromMinutes(5), options.Get("docs").TimeToLive);

        var docs = (SemdisCache)sp.GetRequiredKeyedService<ISemdisCache>("docs"); // keyed generator named after the cache, model id from config
        Assert.Equal(new EmbedderIdentity("docs-model", 8), docs.Embedder.Identity);
        Assert.Equal(new EmbedderIdentity("fake-8d", 8), ((SemdisCache)sp.GetRequiredKeyedService<ISemdisCache>("faq")).Embedder.Identity);
    }

    [Fact]
    public async Task A_Custom_Eviction_Policy_Is_Used_By_Exactly_That_Cache()
    {
        CountingEvictionPolicy? policy = null;
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis()
             .AddCache("custom", c => c.Configure(o => o.SimilarityThreshold = 0.9f).UseEvictionPolicy(_ => policy = new CountingEvictionPolicy()))
             .AddCache("plain", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
        });

        ISemdisCache custom = sp.GetRequiredKeyedService<ISemdisCache>("custom");
        await custom.ForScope(s_scope).SetAsync("hello there", new CachedResponse("hi"), cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(policy);
        Assert.Equal(1, policy.Added);
        _ = sp.GetRequiredKeyedService<ISemdisCache>("plain");
        Assert.Equal(1, policy.Added);
    }

    [Fact]
    public void An_Embedding_Model_That_Reports_No_Metadata_Needs_Explicit_Settings()
    {
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator(reportMetadata: false));
            s.AddSemdis().AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
        });

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredKeyedService<ISemdisCache>("faq"));
        Assert.Contains("model id", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Generator_Without_A_Vector_Size_Is_Refused_With_The_Model_And_A_Working_Fix()
    {
        using var generator = new FakeEmbeddingGenerator(reportDimensions: false);

        string message = Assert.Throws<InvalidOperationException>(() => SemdisCache.Create(generator, 0.9f)).Message;
        Assert.Contains("'fake-8d'", message, StringComparison.Ordinal);
        Assert.Contains("o.Embedding.Dimensions", message, StringComparison.Ordinal);
        Assert.Contains("AsIEmbeddingGenerator(1536)", message, StringComparison.Ordinal);

        var cache = (SemdisCache)SemdisCache.Create("faq", b => b
            .Configure(o => { o.SimilarityThreshold = 0.9f; o.Embedding.Dimensions = 8; })
            .UseEmbeddingGenerator(generator));
        Assert.Equal(new EmbedderIdentity("fake-8d", 8), cache.Embedder.Identity);
    }

    [Fact]
    public void Explicit_Settings_That_Conflict_With_Metadata_Fail()
    {
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis().AddCache("faq", c => c.Configure(o => { o.SimilarityThreshold = 0.9f; o.Embedding.Dimensions = 1536; }));
        });

        Assert.Contains("conflicts", Assert.Throws<InvalidOperationException>(() => sp.GetRequiredKeyedService<ISemdisCache>("faq")).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_Non_DI_And_DI_Paths_Behave_The_Same()
    {
        var generator = new FakeEmbeddingGenerator();
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(generator);
            s.AddSemdis().AddCache("default", c => c.Configure(o => o.SimilarityThreshold = 0.9f));
        });
        ISemdisCache viaDi = sp.GetRequiredService<ISemdisCache>();
        ISemdisCache viaCreate = SemdisCache.Create(generator, 0.9f);
        CancellationToken ct = TestContext.Current.CancellationToken;

        foreach (ISemdisCache cache in new[] { viaDi, viaCreate })
        {
            ISemdisScopedCache handle = cache.ForScope(s_scope);
            await handle.SetAsync("reset my password please", new CachedResponse("Use the link"), cancellationToken: ct);
            Assert.Equal(CacheMatchKind.Exact, (await handle.GetAsync("reset my  password please", ct)).MatchKind);
            Assert.Equal(CacheMatchKind.Semantic, (await handle.GetAsync("please reset my password", ct)).MatchKind);
            Assert.False((await handle.GetAsync("completely different question about shipping", ct)).IsHit);
        }
    }

    [Fact]
    public void The_Non_DI_Path_Validates_Options()
    {
        Assert.Throws<OptionsValidationException>(() => SemdisCache.Create("faq", b => b.UseEmbeddingGenerator(new FakeEmbeddingGenerator())));
        Assert.Throws<OptionsValidationException>(() => SemdisCache.Create(new FakeEmbeddingGenerator(), 1.5f));
    }

    [Fact]
    public void A_Duplicate_Cache_Name_Throws_At_Registration()
    {
        var services = new ServiceCollection();
        ISemdisBuilder builder = services.AddSemdis().AddCache("faq");
        Assert.Throws<InvalidOperationException>(() => builder.AddCache("faq"));
    }

    [Fact]
    public void Component_Options_Are_Named_Per_Cache_Bound_And_Validated()
    {
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Semdis:Caches:a:Components:Dummy:Level"] = "3",
        }).Build();
        int seenA = 0;
        int seenB = 0;
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis(config.GetSection("Semdis"))
             .AddCache("a", c => c.Configure(o => o.SimilarityThreshold = 0.9f).ConfigureComponent<DummyOptions>("Dummy").UseSizeEstimator(ctx => { seenA = ctx.GetComponentOptions<DummyOptions>().Level; return new DefaultSizeEstimator(); }))
             .AddCache("b", c => c.Configure(o => o.SimilarityThreshold = 0.9f).ConfigureComponent<DummyOptions>("Dummy", d => d.Level = 9).UseSizeEstimator(ctx => { seenB = ctx.GetComponentOptions<DummyOptions>().Level; return new DefaultSizeEstimator(); }));
        });

        _ = sp.GetRequiredKeyedService<ISemdisCache>("a");
        _ = sp.GetRequiredKeyedService<ISemdisCache>("b");
        Assert.Equal(3, seenA);
        Assert.Equal(9, seenB);
    }

    [Fact]
    public async Task Invalid_Component_Options_Fail_Startup_Validation()
    {
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis().AddCache("a", c => c.Configure(o => o.SimilarityThreshold = 0.9f).ConfigureComponent<DummyOptions>("Dummy", d => d.Level = 99));
        });

        await Assert.ThrowsAsync<OptionsValidationException>(() => sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task An_Exact_Hit_Through_The_Facade_Allocates_Nothing()
    {
        ISemdisCache cache = SemdisCache.Create(new FakeEmbeddingGenerator(), threshold: 0.9f);
        ISemdisScopedCache handle = cache.ForScope(s_scope);
        CancellationToken ct = TestContext.Current.CancellationToken;
        await handle.SetAsync("what is the refund policy", new CachedResponse("30 days"), cancellationToken: ct);
        for (int i = 0; i < 3; i++)
        {
            await handle.GetAsync("what is the refund policy", ct);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        ValueTask<CacheLookupResult> pending = handle.GetAsync("what is the refund policy", ct);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(pending.IsCompletedSuccessfully);
        Assert.True((await pending).IsHit);
        Assert.Equal(0, allocated);
    }
}
