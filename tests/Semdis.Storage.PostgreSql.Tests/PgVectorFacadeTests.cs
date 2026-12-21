using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>The PostgreSQL store works end to end through the facade, with and without dependency injection, as the docs show it.</summary>
public sealed class PgVectorFacadeTests(PostgresFixture database)
{
    private static readonly SemdisScope s_scope = new()
    {
        TenantId = "contoso",
        AuthorizationScope = "role:customer",
        KnowledgeRevision = "kb-1",
        RequestContext = "faq:v1",
    };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task WithoutContainer_GetOrCreate_SemanticHit_And_LateWrite_Work()
    {
        database.RequireDatabase();
        var factory = new PgVectorStoreFactory(database.DataSource, new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() });
        ISemdisCache cache = SemdisCache.Create("faq", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbedder(_ => new WordEmbedder()).UseStore(factory));
        ISemdisScopedCache handle = cache.ForScope(s_scope);
        int calls = 0;
        ValueTask<CachedResponse> Answer(string text)
        {
            calls++;
            return new ValueTask<CachedResponse>(new CachedResponse(text));
        }

        CachedResponse first = await handle.GetOrCreateAsync("how do I return an item", "portal", (text, _) => Answer(text), cancellationToken: Ct);
        CachedResponse again = await handle.GetOrCreateAsync("how do I return an item", "unused", (text, _) => Answer(text), cancellationToken: Ct);
        CacheLookupResult similar = await handle.GetAsync("return how do I an item", Ct);

        Assert.IsType<PgVectorStore>(Assert.IsAssignableFrom<ISemdisCacheEngine>(cache).Store);
        Assert.Equal(("portal", "portal", 1), (first.Text, again.Text, calls));
        Assert.Equal(CacheMatchKind.Semantic, similar.MatchKind);

        // The scope is invalidated while the answer is computed: the caller gets it, but it is not cached.
        CachedResponse late = await handle.GetOrCreateAsync(
            "where is my order",
            handle,
            async (h, ct) =>
            {
                await h.InvalidateScopeAsync(ct);
                return new CachedResponse("late");
            },
            cancellationToken: Ct);

        Assert.Equal("late", late.Text);
        Assert.False((await handle.GetAsync("where is my order", Ct)).IsHit);
        Assert.False((await handle.GetAsync("how do I return an item", Ct)).IsHit);
    }

    [Fact]
    public async Task WithContainer_UseStoreOfFactoryType_GetsTheDataSourceAndOptionsFromTheContainer()
    {
        database.RequireDatabase();
        var services = new ServiceCollection();
        services.AddSingleton(database.DataSource);
        services.AddSingleton(new PgVectorStoreOptions { Schema = PostgresFixture.NewSchema() });
        services.AddSemdis().AddCache("orders", c => c.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbedder(_ => new WordEmbedder()).UseStore<PgVectorStoreFactory>());
        await using ServiceProvider provider = services.BuildServiceProvider(validateScopes: true);
        ISemdisScopedCache handle = provider.GetRequiredService<ISemdisCacheProvider>().GetCache("orders").ForScope(s_scope);

        await handle.SetAsync("where is my order", new CachedResponse("Open Orders and select Track."), cancellationToken: Ct);

        Assert.Equal("Open Orders and select Track.", (await handle.GetAsync("where is my order", Ct)).Entry?.Response.Text);
    }

    /// <summary>Deterministic 8-dimension bag-of-words embeddings, so reordered words embed identically.</summary>
    private sealed class WordEmbedder : IEmbedder
    {
        public EmbedderIdentity Identity { get; } = new("words-8d", 8);

        public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default)
        {
            float[] vector = new float[8];
            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                vector[word.Length % 8] += 1f;
                vector[word[0] % 8] += 0.5f;
            }

            return new ValueTask<ReadOnlyMemory<float>>(vector);
        }
    }
}
