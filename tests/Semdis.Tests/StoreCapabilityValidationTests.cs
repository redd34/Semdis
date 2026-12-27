using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Stores;

namespace Semdis.Tests;

/// <summary>A store that lacks a capability a setting needs fails at startup with a plain message, and creates no store.</summary>
public sealed class StoreCapabilityValidationTests
{
    private const StoreCapabilities Baseline = StoreCapabilities.Baseline;

    private static InvalidOperationException Compose(StoreCapabilities capabilities, Action<ISemdisCacheBuilder> configure, out LimitedStoreFactory factory)
    {
        var limited = new LimitedStoreFactory(capabilities);
        factory = limited;
        using var generator = new FakeEmbeddingGenerator();
        return Assert.Throws<InvalidOperationException>(() => SemdisCache.Create("orders", b =>
        {
            b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(generator).UseStore(limited);
            configure(b);
        }));
    }

    [Fact]
    public void Time_To_Live_Without_The_Capability_Names_Cache_Setting_And_Capability()
    {
        InvalidOperationException ex = Compose(Baseline, b => b.Configure(o => o.TimeToLive = TimeSpan.FromMinutes(5)), out LimitedStoreFactory factory);

        Assert.Equal(
            "Cache 'orders': TimeToLive is set to 00:05:00 but store 'LimitedStoreFactory' does not support StoreCapabilities.TimeToLive. Remove the setting or use a store that supports it.",
            ex.Message);
        Assert.Equal(0, factory.Created);
    }

    [Theory]
    [InlineData("Limits.MaxEntries")]
    [InlineData("Limits.MaxBytes")]
    [InlineData("Limits.MaxTenantShare")]
    public void Each_Size_Limit_Needs_The_SizeLimits_Capability(string setting)
    {
        InvalidOperationException ex = Compose(Baseline, b => b.Configure(o =>
        {
            switch (setting)
            {
                case "Limits.MaxEntries": o.Limits.MaxEntries = 5; break;
                case "Limits.MaxTenantShare": o.Limits.MaxEntries = 5; o.Limits.MaxTenantShare = 0.5; break;
                default: o.Limits.MaxBytes = 5000; break;
            }
        }), out _);

        Assert.Contains("Cache 'orders': " + setting + " is set to", ex.Message, StringComparison.Ordinal);
        Assert.Contains("StoreCapabilities.SizeLimits", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(StoreCapabilities.Baseline | StoreCapabilities.Tags, "Sources.Save is set to Ids", "StoreCapabilities.Sources")]
    [InlineData(StoreCapabilities.Baseline | StoreCapabilities.Sources, "Sources.AllowRemovalBySource is set to True", "StoreCapabilities.Tags")]
    public void Saving_Sources_Needs_A_Store_That_Keeps_Them_And_Removal_By_Source_Needs_Tags(StoreCapabilities have, string setting, string missing)
    {
        InvalidOperationException ex = Compose(have, b => b.Configure(o => o.Sources.Save = SemdisSourceContent.Ids), out LimitedStoreFactory factory);

        Assert.Contains("Cache 'orders': " + setting, ex.Message, StringComparison.Ordinal);
        Assert.Contains(missing, ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, factory.Created);
    }

    [Theory]
    [InlineData("UseNormalizer")]
    [InlineData("UseVectorIndex")]
    [InlineData("UseEvictionPolicy")]
    [InlineData("UseSizeEstimator")]
    [InlineData("UseMatchGuard")]
    public void Each_Component_Override_Needs_The_ComponentOverrides_Capability(string setting)
    {
        InvalidOperationException ex = Compose(Baseline, b =>
        {
            switch (setting)
            {
                case "UseNormalizer": b.UseNormalizer(_ => new CoverageCountingNormalizer()); break;
                case "UseVectorIndex": b.UseVectorIndex(_ => new CoverageCountingIndexFactory()); break;
                case "UseEvictionPolicy": b.UseEvictionPolicy(_ => new CountingEvictionPolicy()); break;
                case "UseSizeEstimator": b.UseSizeEstimator(_ => new CoverageCountingSizeEstimator()); break;
                default: b.UseMatchGuard(_ => new CoverageCountingGuard()); break;
            }
        }, out _);

        Assert.Contains("Cache 'orders': " + setting + " is configured but store 'LimitedStoreFactory' does not support StoreCapabilities.ComponentOverrides", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_Store_Without_The_Baseline_Is_Rejected()
    {
        InvalidOperationException ex = Compose(StoreCapabilities.None, _ => { }, out LimitedStoreFactory factory);

        Assert.Contains("Cache 'orders': store 'LimitedStoreFactory' does not support StoreCapabilities.", ex.Message, StringComparison.Ordinal);
        Assert.Contains("StoreCapabilities.Baseline", ex.Message, StringComparison.Ordinal);
        Assert.Contains("ScopeVersions", ex.Message, StringComparison.Ordinal);
        Assert.Equal(0, factory.Created);
    }

    [Fact]
    public void Every_Problem_Is_Reported_Together()
    {
        InvalidOperationException ex = Compose(Baseline, b => b.Configure(o =>
        {
            o.TimeToLive = TimeSpan.FromMinutes(5);
            o.Limits.MaxEntries = 5;
        }), out _);

        Assert.Contains("TimeToLive", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Limits.MaxEntries", ex.Message, StringComparison.Ordinal);
        Assert.Equal(2, ex.Message.Split(Environment.NewLine).Length);
    }

    [Fact]
    public void A_Capable_Store_Or_Unset_Settings_Do_Not_Fail()
    {
        using var generator = new FakeEmbeddingGenerator();
        var all = new LimitedStoreFactory(StoreCapabilities.Baseline | StoreCapabilities.TimeToLive | StoreCapabilities.SizeLimits);

        _ = SemdisCache.Create("orders", b => b.Configure(o => { o.SimilarityThreshold = 0.9f; o.TimeToLive = TimeSpan.FromMinutes(5); o.Limits.MaxEntries = 5; }).UseEmbeddingGenerator(generator).UseStore(all));
        _ = SemdisCache.Create("plain", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(generator).UseStore(new LimitedStoreFactory(Baseline)));
        _ = SemdisCache.Create("infinite", b => b.Configure(o => { o.SimilarityThreshold = 0.9f; o.TimeToLive = Timeout.InfiniteTimeSpan; }).UseEmbeddingGenerator(generator).UseStore(new LimitedStoreFactory(Baseline)));

        Assert.Equal(1, all.Created);
    }

    [Fact]
    public async Task Host_Startup_Fails_With_The_Cache_Name_And_The_Plain_Message()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f)
            .AddCache("orders", c => c.Configure(o => o.TimeToLive = TimeSpan.FromMinutes(5)).UseStore(new LimitedStoreFactory(Baseline)));
        using ServiceProvider sp = services.BuildServiceProvider(validateScopes: true);

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(async () => await sp.ValidateOnStartAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Semdis cache 'orders' failed to start", ex.ToString(), StringComparison.Ordinal);
        Assert.Contains("StoreCapabilities.TimeToLive", ex.ToString(), StringComparison.Ordinal);
    }
}
