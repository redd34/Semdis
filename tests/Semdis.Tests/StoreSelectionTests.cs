using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Stores;
using Semdis.InMemory;
using Semdis.Stores;

namespace Semdis.Tests;

/// <summary>Which store factory builds the store of a cache: the default, UseStore, UseInMemory, and named caches that differ.</summary>
public sealed class StoreSelectionTests
{
    private static ServiceProvider Build(Action<IServiceCollection> register)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        register(services);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private static ISemdisStore StoreOf(ServiceProvider sp, string? name = null) =>
        ((SemdisCache)(name is null ? sp.GetRequiredService<ISemdisCache>() : sp.GetRequiredService<ISemdisCacheProvider>().GetCache(name))).Store;

    private static ISemdisStore CreateWithoutDi(Action<ISemdisCacheBuilder> configure)
    {
        using var generator = new FakeEmbeddingGenerator();
        return ((SemdisCache)SemdisCache.Create("plain", b =>
        {
            b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(generator);
            configure(b);
        })).Store;
    }

    [Fact]
    public void Nothing_Configured_Gives_The_InMemory_Store()
    {
        using ServiceProvider sp = Build(s => s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("default"));

        Assert.IsType<InMemoryStore>(StoreOf(sp));
        Assert.IsType<InMemoryStore>(CreateWithoutDi(_ => { }));
    }

    [Fact]
    public void UseStore_Instance_Is_Used()
    {
        var factory = new RecordingStoreFactory();
        using ServiceProvider sp = Build(s => s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("default", c => c.UseStore(factory)));

        _ = StoreOf(sp);

        Assert.Single(factory.Contexts);
    }

    [Fact]
    public void UseStore_Func_Receives_The_Component_Context()
    {
        var factory = new RecordingStoreFactory();
        string? seenName = null;
        using ServiceProvider sp = Build(s => s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("default", c => c.UseStore(ctx =>
        {
            seenName = ctx.CacheName;
            return factory;
        })));

        _ = StoreOf(sp);

        Assert.Equal("default", seenName);
        Assert.Single(factory.Contexts);
    }

    [Fact]
    public void UseStore_Func_Returning_Null_Throws_Instead_Of_Falling_Back()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => CreateWithoutDi(b => b.UseStore(_ => null!)));

        Assert.Contains("plain", ex.Message, StringComparison.Ordinal);
        Assert.Contains("UseStore", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UseStore_Generic_Resolves_The_Factory_From_The_Container()
    {
        using ServiceProvider sp = Build(s => s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("default", c => c.UseStore<RecordingStoreFactory>()));

        _ = StoreOf(sp);

        Assert.Single(sp.GetRequiredService<RecordingStoreFactory>().Contexts);
    }

    [Fact]
    public void Two_Named_Caches_Can_Use_Different_Factories()
    {
        using ServiceProvider sp = Build(s => s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f)
            .AddCache("orders", c => c.UseStore<RecordingStoreFactory>())
            .AddCache("faq", c => c.UseStore<OtherRecordingStoreFactory>())
            .AddCache("plain"));

        _ = StoreOf(sp, "orders");
        _ = StoreOf(sp, "faq");
        ISemdisStore plain = StoreOf(sp, "plain");

        Assert.Equal("orders", Assert.Single(sp.GetRequiredService<RecordingStoreFactory>().Contexts).CacheName);
        Assert.Equal("faq", Assert.Single(sp.GetRequiredService<OtherRecordingStoreFactory>().Contexts).CacheName);
        Assert.IsType<InMemoryStore>(plain);
    }

    [Fact]
    public void Non_DI_Create_Honours_UseStore()
    {
        var factory = new RecordingStoreFactory();

        _ = CreateWithoutDi(b => b.UseStore(factory));

        Assert.Single(factory.Contexts);
    }

    [Fact]
    public void Non_DI_UseStore_Generic_Needs_A_Parameterless_Constructor()
    {
        _ = CreateWithoutDi(b => b.UseStore<RecordingStoreFactory>());

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => CreateWithoutDi(b => b.UseStore<NeedsArgumentStoreFactory>()));
        Assert.Contains("plain", ex.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(NeedsArgumentStoreFactory), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Replacement_Default_Factory_Registered_Before_AddSemdis_Wins()
    {
        var replacement = new RecordingStoreFactory();
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<ISemdisStoreFactory>(replacement);
            s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("default");
        });

        _ = StoreOf(sp);

        Assert.Single(replacement.Contexts);
    }

    [Fact]
    public void UseInMemory_Forces_The_InMemory_Store_Over_A_Replaced_Default()
    {
        var replacement = new RecordingStoreFactory();
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<ISemdisStoreFactory>(replacement);
            s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("default", c => c.UseInMemory());
        });

        Assert.IsType<InMemoryStore>(StoreOf(sp));
        Assert.Empty(replacement.Contexts);
    }

    [Fact]
    public void The_Last_Store_Choice_Wins()
    {
        var first = new RecordingStoreFactory();
        var second = new RecordingStoreFactory();

        _ = CreateWithoutDi(b => b.UseStore(first).UseStore(second));

        Assert.Empty(first.Contexts);
        Assert.Single(second.Contexts);
        Assert.IsType<InMemoryStore>(CreateWithoutDi(b => b.UseStore(first).UseInMemory()));
    }

    [Fact]
    public void The_Context_Carries_Name_Settings_Embedder_And_Clock()
    {
        var factory = new RecordingStoreFactory();
        var time = new CoverageTimeProvider();
        using ServiceProvider sp = Build(s =>
        {
            s.AddSingleton<TimeProvider>(time);
            s.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f)
                .AddCache("orders", c => c.Configure(o => { o.TimeToLive = TimeSpan.FromMinutes(5); o.Limits.MaxEntries = 10; }).UseStore(factory));
        });

        _ = StoreOf(sp, "orders");

        StoreCreationContext context = Assert.Single(factory.Contexts);
        Assert.Equal("orders", context.CacheName);
        Assert.Equal(0.9f, context.Settings.SimilarityThreshold);
        Assert.Equal(TimeSpan.FromMinutes(5), context.Settings.TimeToLive);
        Assert.Equal(10, context.Settings.MaxEntries);
        Assert.Equal(new EmbedderIdentity("fake-8d", 8), context.Embedder);
        Assert.Same(time, context.TimeProvider);
        Assert.NotNull(context.Services);
        Assert.IsType<ComposedStoreCreationContext>(context);
    }
}
