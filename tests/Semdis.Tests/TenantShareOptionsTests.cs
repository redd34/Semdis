using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

/// <summary><see cref="SemdisLimitsOptions.MaxTenantShare"/> is read from configuration, checked at startup and reaches the store.</summary>
public sealed class TenantShareOptionsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(params (string Key, string Value)[] limits)
    {
        Dictionary<string, string?> values = limits.ToDictionary(limit => "Semdis:Caches:orders:Limits:" + limit.Key, limit => (string?)limit.Value, StringComparer.Ordinal);
        values["Semdis:Caches:orders:SimilarityThreshold"] = "0.99";
        return CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis(new ConfigurationBuilder().AddInMemoryCollection(values).Build().GetSection("Semdis")).AddCache("orders");
        });
    }

    [Fact]
    public async Task A_Share_From_Configuration_Keeps_A_Noisy_Tenant_From_Evicting_The_Others()
    {
        using ServiceProvider sp = Build(("MaxEntries", "4"), ("MaxTenantShare", "0.5"));
        ISemdisCache cache = sp.GetRequiredKeyedService<ISemdisCache>("orders");
        ISemdisScopedCache quiet = cache.ForScope(TenantScope("quiet"));
        ISemdisScopedCache noisy = cache.ForScope(TenantScope("noisy"));
        await quiet.SetAsync("quiet question", new CachedResponse("a"), cancellationToken: Ct);
        for (int i = 0; i < 20; i++)
        {
            await noisy.SetAsync("noisy question " + i, new CachedResponse("a"), cancellationToken: Ct);
        }

        Assert.True((await quiet.GetAsync("quiet question", Ct)).IsHit);
        Assert.Equal(3, (await ((SemdisCache)cache).Store.GetStatsAsync(Ct)).EntryCount);
    }

    [Theory]
    [InlineData("0", "10", "Limits:MaxTenantShare must be greater than 0 and at most 1, but was 0.")]
    [InlineData("1.5", "10", "Limits:MaxTenantShare must be greater than 0 and at most 1, but was 1.5.")]
    [InlineData("NaN", "10", "Limits:MaxTenantShare must be greater than 0 and at most 1, but was NaN.")]
    [InlineData("0.5", null, "Limits:MaxTenantShare (0.5) is a share of Limits:MaxEntries and Limits:MaxBytes. Set at least one of them.")]
    [InlineData("0.05", "10", "Limits:MaxTenantShare (0.05) of Limits:MaxEntries (10) is less than one entry, so nothing could be stored.")]
    public async Task A_Share_That_Cannot_Work_Fails_At_Startup(string share, string? maxEntries, string message)
    {
        using ServiceProvider sp = maxEntries is null ? Build(("MaxTenantShare", share)) : Build(("MaxTenantShare", share), ("MaxEntries", maxEntries));

        OptionsValidationException ex = await Assert.ThrowsAsync<OptionsValidationException>(() => sp.ValidateOnStartAsync(Ct));

        Assert.Equal("Cache 'orders': " + message, Assert.Single(ex.Failures));
    }

    [Fact]
    public async Task A_Share_Of_Exactly_One_Entry_Is_Accepted()
    {
        using ServiceProvider sp = Build(("MaxTenantShare", (1.0 / 49).ToString("R", CultureInfo.InvariantCulture)), ("MaxEntries", "49"));

        await sp.ValidateOnStartAsync(Ct);

        Assert.NotNull(sp.GetRequiredKeyedService<ISemdisCache>("orders"));
    }

    private static SemdisScope TenantScope(string tenant) => CoverageHelpers.Scope with { TenantId = tenant };
}
