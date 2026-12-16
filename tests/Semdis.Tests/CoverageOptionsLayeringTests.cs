using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

/// <summary>T1. Intended precedence (prototype report correction 13), later wins: Semdis:Defaults, Semdis:Caches:{name}, ConfigureDefaults code, the cache's Configure code.</summary>
public sealed class CoverageOptionsLayeringTests
{
    private static IConfiguration Config(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static ServiceProvider Build(IConfiguration? config, Action<ISemdisBuilder> register) =>
        CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            register(s.AddSemdis(config?.GetSection("Semdis")));
        });

    private static SemdisCacheOptions Get(ServiceProvider sp, string name) => sp.GetRequiredService<IOptionsMonitor<SemdisCacheOptions>>().Get(name);

    [Fact]
    public void PerCache_Configure_Beats_ConfigureDefaults_Regardless_Of_Call_Order()
    {
        using ServiceProvider before = Build(null, b => b
            .ConfigureDefaults(o => { o.SimilarityThreshold = 0.5f; o.TimeToLive = TimeSpan.FromHours(1); })
            .AddCache("a", c => c.Configure(o => o.SimilarityThreshold = 0.9f)));
        using ServiceProvider after = Build(null, b => b
            .AddCache("a", c => c.Configure(o => o.SimilarityThreshold = 0.9f))
            .ConfigureDefaults(o => { o.SimilarityThreshold = 0.5f; o.TimeToLive = TimeSpan.FromHours(1); }));

        foreach (ServiceProvider sp in new[] { before, after })
        {
            Assert.Equal(0.9f, Get(sp, "a").SimilarityThreshold);
            Assert.Equal(TimeSpan.FromHours(1), Get(sp, "a").TimeToLive);
        }
    }

    [Fact]
    public void Multiple_Configure_Calls_Apply_In_Registration_Order_And_Defaults_Apply_To_Every_Cache()
    {
        using ServiceProvider sp = Build(null, b => b
            .ConfigureDefaults(o => o.Limits.MaxEntries = 10)
            .ConfigureDefaults(o => o.Limits.MaxEntries = 20)
            .AddCache("a", c => c.Configure(o => o.SimilarityThreshold = 0.6f).Configure(o => o.SimilarityThreshold = 0.7f))
            .AddCache("b", c => c.Configure(o => o.SimilarityThreshold = 0.8f)));

        Assert.Equal(0.7f, Get(sp, "a").SimilarityThreshold);
        Assert.Equal(0.8f, Get(sp, "b").SimilarityThreshold);
        Assert.Equal(20, Get(sp, "a").Limits.MaxEntries);
        Assert.Equal(20, Get(sp, "b").Limits.MaxEntries);
    }

    [Fact]
    public void Config_Cache_Section_Beats_Config_Defaults_And_Defaults_Fill_The_Gaps()
    {
        IConfiguration config = Config(new()
        {
            ["Semdis:Defaults:SimilarityThreshold"] = "0.8",
            ["Semdis:Defaults:TimeToLive"] = "01:00:00",
            ["Semdis:Defaults:ExactMatch"] = "Ordinal",
            ["Semdis:Caches:a:SimilarityThreshold"] = "0.95",
            ["Semdis:Caches:a:ExactMatch"] = "NormalizedIgnoreCase",
        });
        using ServiceProvider sp = Build(config, b => b.AddCache("a").AddCache("b"));

        SemdisCacheOptions a = Get(sp, "a");
        SemdisCacheOptions b = Get(sp, "b");
        Assert.Equal(0.95f, a.SimilarityThreshold);
        Assert.Equal(ExactMatchMode.NormalizedIgnoreCase, a.ExactMatch);
        Assert.Equal(TimeSpan.FromHours(1), a.TimeToLive);
        Assert.Equal(0.8f, b.SimilarityThreshold);
        Assert.Equal(ExactMatchMode.Ordinal, b.ExactMatch);
    }

    [Fact]
    public void ConfigureDefaults_Code_Beats_Both_Config_Sections_And_Per_Cache_Code_Beats_It()
    {
        IConfiguration config = Config(new()
        {
            ["Semdis:Defaults:SimilarityThreshold"] = "0.8",
            ["Semdis:Defaults:Limits:MaxEntries"] = "100",
            ["Semdis:Caches:a:SimilarityThreshold"] = "0.95",
            ["Semdis:Caches:a:Limits:MaxEntries"] = "200",
            ["Semdis:Caches:a:Limits:MaxBytes"] = "1000000",
            ["Semdis:Caches:b:SimilarityThreshold"] = "0.95",
        });
        using ServiceProvider sp = Build(config, b => b
            .AddCache("a")
            .AddCache("b", c => c.Configure(o => o.SimilarityThreshold = 0.55f))
            .ConfigureDefaults(o => { o.SimilarityThreshold = 0.7f; o.Limits.MaxEntries = 300; }));

        SemdisCacheOptions a = Get(sp, "a");
        Assert.Equal(0.7f, a.SimilarityThreshold); // ConfigureDefaults code beats Caches:a config
        Assert.Equal(300, a.Limits.MaxEntries);
        Assert.Equal(1_000_000, a.Limits.MaxBytes); // untouched by code, comes from the cache section
        Assert.Equal(0.55f, Get(sp, "b").SimilarityThreshold); // per-cache code beats everything
    }
}
