using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Stores;
using Semdis.Testing.SampleProvider;

namespace Semdis.Tests;

/// <summary>Removing a tenant through the cache facade, with every built-in decorator around the store.</summary>
public sealed class TenantRemovalTests
{
    private const string Question = "How do I return an item?";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SemdisScope Scope(string tenant, string role) => new()
    {
        TenantId = tenant,
        AuthorizationScope = role,
        KnowledgeRevision = "kb-1",
        RequestContext = "faq:v1",
    };

    private static ServiceProvider Build(Action<ISemdisCacheBuilder>? more = null) => CoverageHelpers.Build(services =>
        services.AddSemdis().AddMetrics().AddCircuitBreaker().AddCache("faq", cache =>
        {
            cache.UseEmbeddingGenerator(new FakeEmbeddingGenerator()).Configure(options =>
            {
                options.SimilarityThreshold = 0.9f;
                options.Sources.Save = SemdisSourceContent.Ids;
            });
            more?.Invoke(cache);
        }));

    [Fact]
    public async Task Removes_Every_Scope_Of_The_Tenant_And_An_Answer_That_Was_Being_Computed()
    {
        await using ServiceProvider services = Build();
        ISemdisCache cache = services.GetRequiredService<ISemdisCacheProvider>().GetCache("faq");
        ISemdisScopedCache agent = cache.ForScope(Scope("contoso", "agent"));
        ISemdisScopedCache admin = cache.ForScope(Scope("contoso", "admin"));
        ISemdisScopedCache other = cache.ForScope(Scope("fabrikam", "agent"));
        foreach (ISemdisScopedCache handle in new[] { agent, admin, other })
        {
            await handle.SetAsync(Question, new CachedResponse("answer", [new CachedSource("a")]), cancellationToken: Ct);
        }

        int removed = 0;
        CachedResponse late = await agent.GetOrCreateAsync("Something else entirely?", 0, async (_, token) =>
        {
            removed = await cache.RemoveTenantAsync("contoso", token);
            return new CachedResponse("late");
        }, cancellationToken: Ct);

        Assert.Equal((2, "late"), (removed, late.Text));
        Assert.False((await agent.GetAsync(Question, Ct)).IsHit);
        Assert.False((await admin.GetAsync(Question, Ct)).IsHit);
        Assert.False((await agent.GetAsync("Something else entirely?", Ct)).IsHit);
        Assert.True((await other.GetAsync(Question, Ct)).IsHit);
    }

    [Fact]
    public async Task Store_That_Cannot_Do_It_Says_So_Through_Every_Layer()
    {
        await using ServiceProvider services = Build(c => c.UseStore(new WithoutTenantsFactory()));
        ISemdisCache cache = services.GetRequiredService<ISemdisCacheProvider>().GetCache("faq");

        NotSupportedException error = await Assert.ThrowsAsync<NotSupportedException>(async () => await cache.RemoveTenantAsync("contoso", Ct));

        Assert.Contains(nameof(WithoutTenants), error.Message, StringComparison.Ordinal);
    }

    private sealed class WithoutTenantsFactory : SampleStoreFactory
    {
        public override StoreCapabilities Capabilities => base.Capabilities & ~StoreCapabilities.TenantRemoval;

        protected override ISemdisStore CreateStore(StoreCreationContext context) => new WithoutTenants(context);
    }

    private sealed class WithoutTenants(StoreCreationContext context) : SampleStore(new SampleDatabase(), context)
    {
        protected override bool KeepsTenants => false;
    }
}
