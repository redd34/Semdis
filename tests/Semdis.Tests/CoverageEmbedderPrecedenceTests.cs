using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

/// <summary>
/// T6. Embedder precedence: UseEmbedder, then UseEmbeddingGenerator (instance or factory), then a generator key
/// (code before Embedding:GeneratorKey config), then a generator keyed by the cache name, then an unkeyed generator.
/// </summary>
public sealed class CoverageEmbedderPrecedenceTests
{
    private static ServiceProvider Build(IConfiguration? config, Action<IServiceCollection> register, Action<ISemdisCacheBuilder> configure) =>
        CoverageHelpers.Build(s =>
        {
            register(s);
            s.AddSemdis(config?.GetSection("Semdis")).AddCache("faq", c =>
            {
                c.Configure(o => o.SimilarityThreshold = 0.9f);
                configure(c);
            });
        });

    private static EmbedderIdentity IdentityOf(ServiceProvider sp) => ((SemdisCache)sp.GetRequiredKeyedService<ISemdisCache>("faq")).Embedder.Identity;

    private static void RegisterAll(IServiceCollection s)
    {
        s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator("unkeyed"));
        s.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>("faq", new FakeEmbeddingGenerator("by-name"));
        s.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>("k1", new FakeEmbeddingGenerator("key-one"));
        s.AddKeyedSingleton<IEmbeddingGenerator<string, Embedding<float>>>("k2", new FakeEmbeddingGenerator("key-two"));
    }

    private static IConfiguration KeyConfig(string key) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Semdis:Caches:faq:Embedding:GeneratorKey"] = key,
    }).Build();

    [Fact]
    public async Task UseEmbedder_Beats_Every_Generator_Source_And_The_Generators_Are_Never_Called()
    {
        var generator = new FakeEmbeddingGenerator("instance");
        var embedder = new CoverageCallbackEmbedder("custom");
        using ServiceProvider sp = Build(KeyConfig("k2"), RegisterAll, c => c.UseEmbeddingGenerator(generator).UseEmbeddingGeneratorKey("k1").UseEmbedder(_ => embedder));

        var cache = (SemdisCache)sp.GetRequiredKeyedService<ISemdisCache>("faq");
        await cache.ForScope(CoverageHelpers.Scope).SetAsync("hello world", new CachedResponse("x"), cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(new EmbedderIdentity("custom", 8), cache.Embedder.Identity);
        Assert.Equal(1, embedder.Calls);
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public void A_Generator_Instance_Beats_Keys_And_Unkeyed_Registrations()
    {
        using ServiceProvider sp = Build(KeyConfig("k2"), RegisterAll, c => c.UseEmbeddingGenerator(new FakeEmbeddingGenerator("instance")).UseEmbeddingGeneratorKey("k1"));

        Assert.Equal("instance", IdentityOf(sp).ModelId);
    }

    [Fact]
    public void The_Factory_Overload_Receives_The_Service_Provider_And_Beats_Keys()
    {
        IServiceProvider? seen = null;
        using ServiceProvider sp = Build(KeyConfig("k2"), RegisterAll, c => c.UseEmbeddingGenerator(provider =>
        {
            seen = provider;
            return provider.GetRequiredKeyedService<IEmbeddingGenerator<string, Embedding<float>>>("k1");
        }).UseEmbeddingGeneratorKey("k2"));

        Assert.Equal("key-one", IdentityOf(sp).ModelId);
        Assert.NotNull(seen);
    }

    [Fact]
    public void The_Factory_Overload_Fails_Without_A_Service_Provider()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() =>
            SemdisCache.Create("faq", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(_ => new FakeEmbeddingGenerator())));

        Assert.Contains("service provider", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Code_Key_Beats_The_Config_Key()
    {
        using ServiceProvider sp = Build(KeyConfig("k2"), RegisterAll, c => c.UseEmbeddingGeneratorKey("k1"));

        Assert.Equal("key-one", IdentityOf(sp).ModelId);
    }

    [Fact]
    public void The_Config_Key_Is_Used_When_There_Is_No_Code_Key_And_Beats_Name_And_Unkeyed()
    {
        using ServiceProvider sp = Build(KeyConfig("k2"), RegisterAll, _ => { });

        Assert.Equal("key-two", IdentityOf(sp).ModelId);
    }

    [Fact]
    public void An_Unregistered_Key_Fails_Naming_The_Key()
    {
        using ServiceProvider sp = Build(null, RegisterAll, c => c.UseEmbeddingGeneratorKey("missing"));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredKeyedService<ISemdisCache>("faq"));
        Assert.Contains("missing", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_Keys_The_Generator_Keyed_By_Cache_Name_Beats_The_Unkeyed_One_Which_Is_The_Last_Resort()
    {
        using ServiceProvider named = Build(null, RegisterAll, _ => { });
        using ServiceProvider unkeyed = Build(null, s => s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator("unkeyed")), _ => { });

        Assert.Equal("by-name", IdentityOf(named).ModelId);
        Assert.Equal("unkeyed", IdentityOf(unkeyed).ModelId);
    }

    [Fact]
    public void No_Embedder_At_All_Lists_What_Was_Tried()
    {
        using ServiceProvider sp = Build(null, _ => { }, _ => { });

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredKeyedService<ISemdisCache>("faq"));
        Assert.Contains("UseEmbedder", ex.Message, StringComparison.Ordinal);
        Assert.Contains("faq", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SemdisCache_Create_With_A_Valid_Component_Option_Passes_It_To_The_Factory()
    {
        int level = 0;
        ISemdisCache cache = SemdisCache.Create("faq", b => b
            .Configure(o => o.SimilarityThreshold = 0.9f)
            .UseEmbeddingGenerator(new FakeEmbeddingGenerator())
            .ConfigureComponent<DummyOptions>("Dummy", d => d.Level = 7)
            .ConfigureComponent<DummyOptions>("Dummy", d => d.Level++)
            .UseSizeEstimator(ctx =>
            {
                level = ctx.GetComponentOptions<DummyOptions>().Level;
                return new CoverageCountingSizeEstimator();
            }));

        Assert.NotNull(cache);
        Assert.Equal(8, level); // configure actions apply in registration order
    }

    [Fact]
    public void SemdisCache_Create_With_An_Invalid_Component_Option_Fails_Composition()
    {
        Assert.Throws<ValidationException>(() => SemdisCache.Create("faq", b => b
            .Configure(o => o.SimilarityThreshold = 0.9f)
            .UseEmbeddingGenerator(new FakeEmbeddingGenerator())
            .ConfigureComponent<DummyOptions>("Dummy", d => d.Level = 99)
            .UseSizeEstimator(ctx =>
            {
                _ = ctx.GetComponentOptions<DummyOptions>();
                return new CoverageCountingSizeEstimator();
            })));
    }

    [Fact]
    public void SemdisCache_Create_Component_Options_Default_When_Only_The_Section_Is_Declared()
    {
        int level = 0;
        _ = SemdisCache.Create("faq", b => b
            .Configure(o => o.SimilarityThreshold = 0.9f)
            .UseEmbeddingGenerator(new FakeEmbeddingGenerator())
            .ConfigureComponent<DummyOptions>("Dummy")
            .UseSizeEstimator(ctx =>
            {
                level = ctx.GetComponentOptions<DummyOptions>().Level;
                return new CoverageCountingSizeEstimator();
            }));

        Assert.Equal(1, level);
    }
}
