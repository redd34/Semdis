using Semdis.Abstractions.Sources;
using Semdis.InMemory;
using Semdis.Testing.SampleProvider;

namespace Semdis.Tests;

/// <summary>Sources through the cache handle, on the in-memory store and on a database-style store.</summary>
public sealed class SourceFacadeTests
{
    private const string Question = "How do I return an item?";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SemdisCache Create(Action<SemdisCacheOptions> options, bool database = false, Action<ISemdisCacheBuilder>? more = null) => (SemdisCache)SemdisCache.Create("docs", b =>
    {
        b.UseEmbeddingGenerator(new FakeEmbeddingGenerator()).Configure(o => { o.SimilarityThreshold = 0.9f; options(o); });
        if (database)
        {
            b.UseStore(new SampleStoreFactory());
        }

        more?.Invoke(b);
    });

    private static void SaveReferences(SemdisCacheOptions options) => options.Sources.Save = SemdisSourceContent.References;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Sources_Come_Back_And_A_Withdrawn_Document_Removes_Every_Answer_That_Used_It(bool database)
    {
        ISemdisScopedCache cache = Create(SaveReferences, database).ForScope(CoverageHelpers.Scope);
        await cache.SetAsync(Question, new CachedResponse("answer", [new("a") { Title = "A" }, new("b")]), cancellationToken: Ct);
        await cache.SetAsync("Something else entirely?", new CachedResponse([new CachedSource("a")]), cancellationToken: Ct);
        await cache.SetAsync("A third thing?", new CachedResponse("answer", [new("b")]), cancellationToken: Ct);
        CachedResponse created = await cache.GetOrCreateAsync(Question, 0, (_, _) => throw new InvalidOperationException("a hit does not call this"), cancellationToken: Ct);
        long before = await cache.GetScopeVersionAsync(Ct);

        int removed = await cache.RemoveBySourceAsync("a", Ct);

        Assert.Equal(["A", null], created.Sources.Select(source => source.Title));
        Assert.Equal(2, removed);
        Assert.False((await cache.GetAsync(Question, Ct)).IsHit);
        Assert.True((await cache.GetAsync("A third thing?", Ct)).IsHit);

        // An answer that was being computed from the old document is not saved.
        Assert.Null(await cache.SetAsync(Question, new CachedResponse("late", [new("a")]), new CacheEntryOptions { ExpectedScopeVersion = before }, Ct));
    }

    [Fact]
    public async Task Cache_That_Saves_No_Sources_Keeps_The_Answer_And_Refuses_What_Cannot_Work()
    {
        SemdisCache cache = Create(_ => { });
        ISemdisScopedCache handle = cache.ForScope(CoverageHelpers.Scope);

        var usage = new TokenUsage { InputTokens = 812, OutputTokens = 96 };
        CacheEntry? entry = await handle.SetAsync(Question, new CachedResponse("answer", [new("a")]).WithUsage(usage), cancellationToken: Ct);
        CachedResponse list = await handle.GetOrCreateAsync("Which documents?", 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse([new CachedSource("a")])), cancellationToken: Ct);

        Assert.IsType<InMemoryStore>(cache.Store);
        Assert.Empty(entry!.Response.Sources);
        Assert.Equal(usage, entry.Response.Usage);
        CacheEntry direct = await cache.Store.StoreAsync(CoverageHelpers.Scope.Bind(cache.Embedder.Identity), "direct", new CachedResponse("answer", [new("a")]), new float[] { 1, 0, 0, 0, 0, 0, 0, 0 }, cancellationToken: Ct);
        Assert.Empty(direct.Response.Sources); // also past the handle
        Assert.Single(list.Sources);
        Assert.False((await handle.GetAsync("Which documents?", Ct)).IsHit);
        Assert.Contains("Sources:Save", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await handle.SetAsync("x", list, cancellationToken: Ct))).Message, StringComparison.Ordinal);
        Assert.Contains("Sources:Save", (await Assert.ThrowsAsync<InvalidOperationException>(async () => await handle.RemoveBySourceAsync("a", Ct))).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Refused_Answer_Is_Still_Returned_To_The_Caller()
    {
        var policy = new SwitchPolicy();
        ISemdisScopedCache cache = Create(SaveReferences, more: b => b.UseSourcePolicy(_ => policy)).ForScope(CoverageHelpers.Scope);

        CachedResponse created = await cache.GetOrCreateAsync(Question, 0, (_, _) => new ValueTask<CachedResponse>(new CachedResponse("answer", [new("a")])), cancellationToken: Ct);

        Assert.Equal("answer", created.Text);
        Assert.False((await cache.GetAsync(Question, Ct)).IsHit);
        policy.Accept = true;
        Assert.NotNull(await cache.SetAsync(Question, created, cancellationToken: Ct));
    }

    [Fact]
    public async Task Entry_Limit_Works_With_A_Store_That_Has_No_Limits_Of_Its_Own()
    {
        ISemdisScopedCache cache = Create(o => o.Limits.MaxEntryBytes = 600, database: true).ForScope(CoverageHelpers.Scope);

        Assert.NotNull(await cache.SetAsync("small", new CachedResponse("ok"), cancellationToken: Ct));
        Assert.Null(await cache.SetAsync("big", new CachedResponse(new string('x', 600)), cancellationToken: Ct));
    }

    [Fact]
    public async Task In_Memory_Limit_Counts_The_Sources()
    {
        ISemdisScopedCache cache = Create(o => { SaveReferences(o); o.Limits.MaxEntryBytes = 2000; }).ForScope(CoverageHelpers.Scope);

        Assert.NotNull(await cache.SetAsync(Question, new CachedResponse("ok"), cancellationToken: Ct));
        Assert.Null(await cache.SetAsync(Question, new CachedResponse("ok", [new("a") { Uri = new string('u', 1000) }]), cancellationToken: Ct));
    }

    [Fact]
    public void Policy_Factory_That_Returns_Nothing_Fails_With_The_Cache_Name()
        => Assert.Contains("'docs'", Assert.Throws<InvalidOperationException>(() => Create(SaveReferences, more: b => b.UseSourcePolicy(_ => null!))).Message, StringComparison.Ordinal);

    private sealed class SwitchPolicy : ISourcePolicy
    {
        public bool Accept { get; set; }

        public SourceDecision Evaluate(SourcePolicyContext context) => Accept ? SourceDecision.Accept : SourceDecision.Reject();
    }
}
