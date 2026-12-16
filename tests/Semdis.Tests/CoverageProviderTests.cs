using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Tests;

/// <summary>T5: provider lookup and unkeyed resolution rules.</summary>
public sealed class CoverageProviderTests
{
    private static ServiceProvider Build(params string[] names) =>
        CoverageHelpers.Build(s =>
        {
            s.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
            ISemdisBuilder builder = s.AddSemdis();
            foreach (string name in names)
            {
                builder.AddCache(name, c => c.Configure(o => o.SimilarityThreshold = 0.9f));
            }
        });

    [Fact]
    public void An_Unknown_Name_Throws_And_Lists_The_Registered_Names()
    {
        using ServiceProvider sp = Build("faq", "docs");
        ISemdisCacheProvider provider = sp.GetRequiredService<ISemdisCacheProvider>();

        KeyNotFoundException ex = Assert.Throws<KeyNotFoundException>(() => provider.GetCache("nope"));

        Assert.Contains("'nope'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("faq", ex.Message, StringComparison.Ordinal);
        Assert.Contains("docs", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TryGetCache_Is_False_For_Unknown_And_Is_Case_Sensitive_And_True_For_Known()
    {
        using ServiceProvider sp = Build("faq");
        ISemdisCacheProvider provider = sp.GetRequiredService<ISemdisCacheProvider>();

        Assert.False(provider.TryGetCache("nope", out ISemdisCache? missing));
        Assert.Null(missing);
        Assert.False(provider.TryGetCache("FAQ", out _));
        Assert.True(provider.TryGetCache("faq", out ISemdisCache? found));
        Assert.Equal("faq", found.Name);
        Assert.Same(found, provider.GetCache("faq"));
    }

    [Fact]
    public void A_Single_Registered_Cache_Resolves_Unkeyed_Whatever_Its_Name_And_Is_The_Same_Instance()
    {
        using ServiceProvider sp = Build("faq");

        Assert.Same(sp.GetRequiredKeyedService<ISemdisCache>("faq"), sp.GetRequiredService<ISemdisCache>());
    }

    [Fact]
    public void With_Several_Caches_The_One_Named_Default_Resolves_Unkeyed()
    {
        using ServiceProvider sp = Build("faq", "default", "docs");

        Assert.Equal("default", sp.GetRequiredService<ISemdisCache>().Name);
    }

    [Fact]
    public void With_Several_Caches_And_No_Default_Unkeyed_Resolution_Fails_Naming_The_Candidates()
    {
        using ServiceProvider sp = Build("faq", "docs");

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ISemdisCache>());
        Assert.Contains("faq", ex.Message, StringComparison.Ordinal);
        Assert.Contains("docs", ex.Message, StringComparison.Ordinal);
        Assert.Contains("default", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void With_No_Caches_Unkeyed_Resolution_Fails_And_The_Provider_Is_Empty()
    {
        using ServiceProvider sp = Build();

        Assert.Empty(sp.GetRequiredService<ISemdisCacheProvider>().Names);
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<ISemdisCache>());
    }
}
