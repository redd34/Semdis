using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

/// <summary>The settings for sources: where they come from, and what fails at startup.</summary>
public sealed class SourceOptionsTests
{
    private static SemdisCacheOptions Read(Dictionary<string, string?> configuration, Action<SemdisCacheOptions>? defaults = null, Action<SemdisCacheOptions>? own = null)
    {
        IConfiguration root = new ConfigurationBuilder().AddInMemoryCollection(configuration).Build();
        using ServiceProvider services = CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            s.AddSemdis(root.GetSection("Semdis"))
                .ConfigureDefaults(o => { o.SimilarityThreshold = 0.9f; defaults?.Invoke(o); })
                .AddCache("docs", c => c.Configure(o => own?.Invoke(o)));
        });
        return services.GetRequiredService<IOptionsMonitor<SemdisCacheOptions>>().Get("docs");
    }

    [Fact]
    public void Nothing_Is_Saved_By_Default()
    {
        SemdisSourceOptions sources = Read([]).Sources;

        Assert.Equal(SemdisSourceContent.None, sources.Save);
        Assert.Equal((20, 2000, 65536, true), (sources.MaxSources, sources.MaxPassageChars, sources.MaxTotalBytes, sources.AllowRemovalBySource));
    }

    [Fact]
    public void Later_Layers_Win_And_Metadata_Fields_Add_Up()
    {
        SemdisSourceOptions sources = Read(
            new()
            {
                ["Semdis:Defaults:Sources:Save"] = "Ids",
                ["Semdis:Defaults:Sources:MaxSources"] = "5",
                ["Semdis:Defaults:Sources:MaxTotalBytes"] = "1000",
                ["Semdis:Defaults:Sources:MetadataFields:0"] = "page",
                ["Semdis:Caches:docs:Sources:Save"] = "References",
                ["Semdis:Caches:docs:Sources:MaxSources"] = "6",
                ["Semdis:Caches:docs:Sources:AllowRemovalBySource"] = "false",
                ["Semdis:Caches:docs:Sources:MetadataFields:0"] = "department",
            },
            defaults => defaults.Sources.MaxSources = 7,
            own => own.Sources.MaxPassageChars = 300).Sources;

        Assert.Equal(SemdisSourceContent.References, sources.Save);
        Assert.Equal((7, 300, 1000, false), (sources.MaxSources, sources.MaxPassageChars, sources.MaxTotalBytes, sources.AllowRemovalBySource));
        Assert.Equal(["department", "page"], sources.MetadataFields.Order(StringComparer.Ordinal));
    }

    // The binder adds up the names. The sum must not be a setting that saves more than either of them.
    [Theory]
    [InlineData("Ids, References")]
    [InlineData("Ids, Passages")]
    [InlineData("References, Passages")]
    [InlineData("Everything")]
    public void Value_That_Is_Not_One_Name_Fails(string save)
        => Assert.ThrowsAny<Exception>(() => Read(new() { ["Semdis:Caches:docs:Sources:Save"] = save }));

    public static TheoryData<string, Action<SemdisSourceOptions>> Invalid => new()
    {
        { "Sources:Save", o => o.Save = (SemdisSourceContent)9 },
        { "Sources:MaxSources", o => o.MaxSources = 0 },
        { "Sources:MaxSources", o => o.MaxSources = CacheEntryOptions.MaxSources + 1 },
        { "Sources:MaxPassageChars", o => o.MaxPassageChars = 0 },
        { "Sources:MaxTotalBytes", o => o.MaxTotalBytes = 0 },
        { "Sources:MetadataFields", o => { o.Save = SemdisSourceContent.Ids; o.MetadataFields.Add("page"); } },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Settings_That_Cannot_Work_Fail_And_Name_The_Cache_And_The_Setting(string setting, Action<SemdisSourceOptions> change)
    {
        OptionsValidationException error = Assert.Throws<OptionsValidationException>(() => Read([], own: o => change(o.Sources)));

        Assert.Contains("Cache 'docs'", error.Message, StringComparison.Ordinal);
        Assert.Contains(setting, error.Message, StringComparison.Ordinal);
    }
}
