using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Tests;

/// <summary><c>UseTwoStepIndex</c>: its settings come from configuration and code, and its memory counts against the limits.</summary>
public sealed class TwoStepIndexRegistrationTests
{
    private const int Dimensions = 1536; // long enough that the slice size changes the bytes per vector
    private const string Section = "Semdis:Caches:faq:Components:TwoStepIndex:";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(null, true)]
    [InlineData("false", false)] // the per-server switch: no code change
    public async Task Configuration_Can_Switch_The_Index_Off(string? enabled, bool expected)
    {
        await using ServiceProvider services = Build(enabled is null ? [] : new() { [Section + "Enabled"] = enabled }, cache => cache.UseTwoStepIndex());

        Assert.Equal(ExpectedBytes(new TwoStepIndexOptions { Enabled = expected }), await ExtraBytesAsync(services.GetRequiredKeyedService<ISemdisCache>("faq")));
    }

    [Fact]
    public async Task Without_A_Container_Settings_Come_From_Code()
    {
        ISemdisCache cache = SemdisCache.Create("faq", b => Configure(b).UseTwoStepIndex(o => o.SliceDimensions = 192));

        Assert.Equal(ExpectedBytes(new TwoStepIndexOptions { SliceDimensions = 192 }), await ExtraBytesAsync(cache));
    }

    [Fact]
    public async Task Its_Memory_Is_Added_To_A_Custom_Size_Estimate()
    {
        ISemdisCache cache = SemdisCache.Create("faq", b => Configure(b).UseSizeEstimator(_ => new FixedSizeEstimator()).UseTwoStepIndex());

        Assert.Equal(FixedSizeEstimator.Bytes + ExpectedBytes(new TwoStepIndexOptions()), await StoredBytesAsync(cache));
    }

    [Fact]
    public async Task An_Invalid_Setting_Fails_With_Its_Name()
    {
        await using ServiceProvider services = Build(new() { [Section + "SliceDimensions"] = "100" }, cache => cache.UseTwoStepIndex());

        OptionsValidationException error = Assert.Throws<OptionsValidationException>(() => services.GetRequiredKeyedService<ISemdisCache>("faq"));

        Assert.Contains("SliceDimensions", error.Message, StringComparison.Ordinal);
    }

    private static ServiceProvider Build(Dictionary<string, string?> values, Action<ISemdisCacheBuilder> register)
    {
        IConfiguration configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        return CoverageHelpers.Build(services => services.AddSemdis(configuration.GetSection("Semdis")).AddCache("faq", cache => register(Configure(cache))));
    }

    private static ISemdisCacheBuilder Configure(ISemdisCacheBuilder builder) =>
        builder.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(new FakeEmbeddingGenerator("fake-1536d", Dimensions));

    private static long ExpectedBytes(TwoStepIndexOptions options) => new TwoStepVectorIndexFactory(options).EstimateBytesPerVector(Dimensions);

    private static async Task<long> ExtraBytesAsync(ISemdisCache cache) =>
        await StoredBytesAsync(cache) - await StoredBytesAsync(SemdisCache.Create("plain", b => Configure(b)));

    private static async Task<long> StoredBytesAsync(ISemdisCache cache)
    {
        await cache.ForScope(CoverageHelpers.Scope).SetAsync("how do returns work", new CachedResponse("like this"), cancellationToken: Ct);
        return (await ((SemdisCache)cache).Store.GetStatsAsync(Ct)).EstimatedBytes;
    }

    private sealed class FixedSizeEstimator : ISizeEstimator
    {
        public const long Bytes = 1000;

        public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry) => Bytes;
    }
}
