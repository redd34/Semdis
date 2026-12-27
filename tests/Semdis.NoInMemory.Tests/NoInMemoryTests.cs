using Microsoft.Data.Sqlite;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Extensions.AI.Options;
using Semdis.Interfaces;
using Semdis.Storage.Sqlite;

namespace Semdis.NoInMemory.Tests;

/// <summary>
/// An application that leaves the in-memory engine out: the output folder of this project has no Semdis.InMemory.dll. Everything that a
/// database store needs must work, and a cache that needs the engine must say what to do.
/// </summary>
public sealed class NoInMemoryTests : IDisposable
{
    private const string Question = "how do I return an item";
    private const string SameWords = "return how do I an item";

    private static readonly SemdisScope s_scope = new() { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "1", RequestContext = "faq" };

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("semdis-no-in-memory-");
    private readonly FakeModel _model = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ConnectionString => "Data Source=" + Path.Combine(_folder.FullName, "semdis.db");

    public void Dispose()
    {
        // Windows does not delete an open file, and a pooled connection keeps it open.
        using (var connection = new SqliteConnection(ConnectionString))
        {
            SqliteConnection.ClearPool(connection);
        }

        _folder.Delete(recursive: true);
        _model.Dispose();
    }

    [Fact]
    public async Task AddSemdis_WithADatabaseStore_StartsAndFindsAnswers()
    {
        await using ServiceProvider services = Build(cache => cache.UseStore(new SqliteStoreFactory(ConnectionString)));

        await StartAsync(services);

        await AssertFindsAnswersAsync(services.GetRequiredKeyedService<ISemdisCache>("orders"));
    }

    [Fact]
    public async Task AddSemdis_WithADatabaseStoreAsTheDefault_StartsAndFindsAnswers()
    {
        await using ServiceProvider services = Build(_ => { }, new SqliteStoreFactory(ConnectionString));

        await StartAsync(services);

        await AssertFindsAnswersAsync(services.GetRequiredKeyedService<ISemdisCache>("orders"));
    }

    [Fact]
    public Task Create_WithADatabaseStore_FindsAnswers() => AssertFindsAnswersAsync(CreateDatabaseCache());

    [Fact]
    public async Task ChatMiddleware_WithADatabaseStore_ServesTheCachedAnswer()
    {
        using IChatClient client = new ChatClientBuilder(_model).UseSemdis(CreateDatabaseCache(), chat => chat
            .UseSingleTenantScope("public", "1")
            .Configure(o =>
            {
                o.Mode = SemdisChatMode.Serve;
                SemdisChatTimeouts t = o.Timeouts; // this is not a test of speed
                t.TotalPreProviderBudget = t.ScopeResolution = t.ExactLookup = t.Embedding = t.SemanticLookup = t.Admission = TimeSpan.FromSeconds(20);
            })).Build();
        var options = new ChatOptions { Temperature = 0 };

        await client.GetResponseAsync(Question, options, Ct);
        ChatResponse served = await client.GetResponseAsync(SameWords, options, Ct);

        Assert.Equal(("answer 1", 1), (served.Text, _model.ChatCalls));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Startup_ReportsTheCacheThatNeedsTheInMemoryStore(bool chosen)
    {
        await using ServiceProvider services = Build(cache => _ = chosen ? cache.UseInMemory() : cache);

        OptionsValidationException ex = await Assert.ThrowsAsync<OptionsValidationException>(() => StartAsync(services));

        Assert.Contains("Semdis cache 'orders' failed to start", ex.Message, StringComparison.Ordinal);
        AssertNamesTheRemedies(ex.Message);
    }

    [Fact]
    public void Create_WithoutAStore_NamesTheCacheAndTheRemedies()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => SemdisCache.Create("orders", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(_model)));

        Assert.Contains("'orders'", ex.Message, StringComparison.Ordinal);
        AssertNamesTheRemedies(ex.Message);
        Assert.IsType<FileNotFoundException>(ex.InnerException);
    }

    private static void AssertNamesTheRemedies(string message)
    {
        Assert.Contains("UseStore", message, StringComparison.Ordinal);
        Assert.Contains("ExcludeAssets", message, StringComparison.Ordinal);
    }

    private static async Task AssertFindsAnswersAsync(ISemdisCache cache)
    {
        ISemdisScopedCache scoped = cache.ForScope(s_scope);
        await scoped.SetAsync(Question, new CachedResponse("In the portal."), cancellationToken: Ct);

        Assert.Equal(CacheMatchKind.Exact, (await scoped.GetAsync(Question, Ct)).MatchKind);
        Assert.Equal(CacheMatchKind.Semantic, (await scoped.GetAsync(SameWords, Ct)).MatchKind);
    }

    private static Task StartAsync(ServiceProvider services) => services.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(Ct);

    // Every opt-in feature is on, because each one could load the engine too.
    private ServiceProvider Build(Action<ISemdisCacheBuilder> configure, ISemdisStoreFactory? defaultStore = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_model);
        if (defaultStore is not null)
        {
            services.AddSingleton(defaultStore);
        }

        services.AddSemdis()
            .AddMetrics()
            .AddSweeper()
            .AddCircuitBreaker()
            .ConfigureDefaults(o =>
            {
                o.SimilarityThreshold = 0.9f;
                o.ShareConcurrentMisses = true;
                o.Sources.Save = SemdisSourceContent.References;
            })
            .AddCache("orders", configure);
        return services.BuildServiceProvider(validateScopes: true);
    }

    private ISemdisCache CreateDatabaseCache() => SemdisCache.Create("orders", b => b
        .Configure(o => o.SimilarityThreshold = 0.9f)
        .UseEmbeddingGenerator(_model)
        .UseStore(new SqliteStoreFactory(ConnectionString)));
}
