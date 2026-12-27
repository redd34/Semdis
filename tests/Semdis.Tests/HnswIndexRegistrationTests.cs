using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

/// <summary><c>UseHnswIndex</c>: its settings come from configuration and code, and its memory counts against the limits.</summary>
public sealed class HnswIndexRegistrationTests
{
    private const string Section = "Semdis:Caches:faq:Components:HnswIndex:";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("Enabled", "false")] // the per-server switch: no code change
    [InlineData("MaxLinks", "8")]
    public async Task Settings_Come_From_Configuration(string setting, string value)
    {
        await using ServiceProvider services = Build(setting, value);

        var expected = new HnswIndexOptions();
        new ConfigurationBuilder().AddInMemoryCollection([new(setting, value)]).Build().Bind(expected);
        Assert.NotEqual(ExpectedBytes(new HnswIndexOptions()), ExpectedBytes(expected));
        Assert.Equal(ExpectedBytes(expected), await ExtraBytesAsync(services.GetRequiredKeyedService<ISemdisCache>("faq")));
    }

    [Fact]
    public async Task Without_A_Container_Settings_Come_From_Code()
    {
        ISemdisCache cache = SemdisCache.Create("faq", b => Configure(b).UseHnswIndex(o => o.MaxLinks = 32));

        Assert.Equal(ExpectedBytes(new HnswIndexOptions { MaxLinks = 32 }), await ExtraBytesAsync(cache));
    }

    [Fact]
    public async Task An_Invalid_Setting_Fails_With_Its_Name()
    {
        await using ServiceProvider services = Build("SearchCandidates", "0");

        OptionsValidationException error = Assert.Throws<OptionsValidationException>(() => services.GetRequiredKeyedService<ISemdisCache>("faq"));

        Assert.Contains("SearchCandidates", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Build(string setting, string value)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection([new(Section + setting, value)]).Build();
        return CoverageHelpers.Build(services => services.AddSemdis(configuration.GetSection("Semdis")).AddCache("faq", cache => Configure(cache).UseHnswIndex()));
    }

    private static ISemdisCacheBuilder Configure(ISemdisCacheBuilder builder) =>
        builder.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(new FakeEmbeddingGenerator());

    private static long ExpectedBytes(HnswIndexOptions options) => new HnswVectorIndexFactory(options).EstimateBytesPerVector(dimensions: 8);

    private static async Task<long> ExtraBytesAsync(ISemdisCache cache) =>
        await StoredBytesAsync(cache) - await StoredBytesAsync(SemdisCache.Create("plain", b => Configure(b)));

    private static async Task<long> StoredBytesAsync(ISemdisCache cache)
    {
        await cache.ForScope(CoverageHelpers.Scope).SetAsync("how do returns work", new CachedResponse("like this"), cancellationToken: Ct);
        return (await ((SemdisCache)cache).Store.GetStatsAsync(Ct)).EstimatedBytes;
    }
}
