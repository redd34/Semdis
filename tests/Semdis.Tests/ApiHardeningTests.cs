using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

public sealed class ApiHardeningTests
{
    private static readonly SemdisScope s_scope = new() { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "k", RequestContext = "r" };

    [Fact]
    public void ForScope_Memoization_Is_Bounded()
    {
        ISemdisCache cache = SemdisCache.Create(new FakeEmbeddingGenerator(), 0.9f);
        ISemdisScopedCache first = cache.ForScope(s_scope);
        Assert.Same(first, cache.ForScope(s_scope with { }));
        for (int i = 0; i < 2000; i++)
        {
            _ = cache.ForScope(s_scope with { KnowledgeRevision = "rev" + i });
        }

        var field = typeof(SemdisCache).GetField("_handles", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
        var map = (System.Collections.ICollection)field.GetValue(cache)!;
        Assert.True(map.Count <= 1024);
        Assert.Same(first, cache.ForScope(s_scope));
    }

    [Fact]
    public async Task Startup_Validation_Resolves_Every_Cache_And_Names_The_Failing_One()
    {
        var services = new ServiceCollection();
        services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("broken"); // no embedding generator registered
        using ServiceProvider sp = services.BuildServiceProvider(validateScopes: true);
        Exception ex = await Assert.ThrowsAnyAsync<Exception>(async () => await sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));
        Assert.Contains("Semdis cache 'broken' failed to start", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_Validation_Passes_For_Valid_Caches()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("a").AddCache("b");
        using ServiceProvider sp = services.BuildServiceProvider(validateScopes: true);
        await sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Second_AddSemdis_Shares_Registrations()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("a");
        services.AddSemdis().AddCache("b");
        using ServiceProvider sp = services.BuildServiceProvider(validateScopes: true);
        ISemdisCacheProvider provider = sp.GetRequiredService<ISemdisCacheProvider>();
        Assert.Equal(["a", "b"], provider.Names);
        Assert.Equal("b", provider.GetCache("b").Name);
        Assert.Throws<InvalidOperationException>(() => services.AddSemdis().AddCache("a"));
    }

    [Fact]
    public async Task Invalid_Arguments_Are_Rejected_Before_Embedding()
    {
        var generator = new FakeEmbeddingGenerator();
        ISemdisScopedCache scoped = SemdisCache.Create(generator, 0.9f).ForScope(s_scope);
        var response = new CachedResponse("x");
        CancellationToken ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<ArgumentException>(async () => await scoped.GetAsync("", ct));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await scoped.GetAsync(null!, ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await scoped.SetAsync("", response, cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentNullException>(async () => await scoped.SetAsync("q", null!, cancellationToken: ct));
        await Assert.ThrowsAsync<ArgumentException>(async () => await scoped.GetOrCreateAsync("", _ => ValueTask.FromResult(response), cancellationToken: ct));
        await Assert.ThrowsAsync<OperationCanceledException>(async () => await scoped.GetAsync("q", new CancellationToken(canceled: true)));
        Assert.Equal(0, generator.Calls);
    }

    [Fact]
    public async Task Stateless_GetOrCreate_Computes_Once_And_Then_Hits()
    {
        ISemdisScopedCache scoped = SemdisCache.Create(new FakeEmbeddingGenerator(), 0.9f).ForScope(s_scope);
        int calls = 0;
        ValueTask<CachedResponse> Factory(CancellationToken _)
        {
            calls++;
            return ValueTask.FromResult(new CachedResponse("answer"));
        }

        CancellationToken ct = TestContext.Current.CancellationToken;
        await scoped.GetOrCreateAsync("what is semdis", Factory, cancellationToken: ct);
        CachedResponse second = await scoped.GetOrCreateAsync("what is semdis", Factory, cancellationToken: ct);
        Assert.Equal(1, calls);
        Assert.Equal("answer", second.Text);
    }
}
