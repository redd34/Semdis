using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Semdis.Extensions.AI.Tests;

public sealed class ApiFixTests
{
    private static ServiceCollection Services(params string[] caches)
    {
        IConfigurationRoot config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        ISemdisBuilder builder = services.AddSemdis(config.GetSection("Semdis")).ConfigureDefaults(o => o.SimilarityThreshold = 0.9f);
        foreach (string name in caches)
        {
            builder.AddCache(name);
        }

        services.AddSemdisChat(caches[0], config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => new CountingChatClient()).UseSemdis();
        return services;
    }

    [Fact]
    public void UseSemdis_without_name_uses_the_only_cache()
    {
        using ServiceProvider sp = Services("faq").BuildServiceProvider();

        Assert.NotNull(sp.GetRequiredService<IChatClient>().GetService<SemdisChatClient>());
    }

    [Fact]
    public void UseSemdis_without_name_prefers_default_among_several()
    {
        using ServiceProvider sp = Services("default", "other").BuildServiceProvider();

        Assert.NotNull(sp.GetRequiredService<IChatClient>().GetService<SemdisChatClient>());
    }

    [Fact]
    public void UseSemdis_without_name_throws_naming_caches_when_ambiguous()
    {
        using ServiceProvider sp = Services("a", "b").BuildServiceProvider();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IChatClient>());
        Assert.Contains("a, b", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Same_instance_as_adapter_and_contributor_does_not_throw()
    {
        IConfigurationRoot config = new ConfigurationBuilder().Build();
        var adapter = new DualAdapter();
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis(config.GetSection("Semdis")).ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("faq");
        services.AddSingleton<IChatProviderAdapter>(adapter);
        services.AddSingleton<IFingerprintContributor>(adapter);
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1").AddProviderAdapter(adapter));
        services.AddChatClient(_ => new CountingChatClient()).UseSemdis("faq");
        using ServiceProvider sp = services.BuildServiceProvider();

        Assert.NotNull(sp.GetRequiredService<IChatClient>());
    }

    [Fact]
    public void Different_instances_sharing_a_name_still_throw()
    {
        IConfigurationRoot config = new ConfigurationBuilder().Build();
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis(config.GetSection("Semdis")).ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("faq");
        services.AddSingleton<IFingerprintContributor>(new DualAdapter());
        services.AddSingleton<IFingerprintContributor>(new DualAdapter());
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => new CountingChatClient()).UseSemdis("faq");
        using ServiceProvider sp = services.BuildServiceProvider();

        Assert.Throws<ArgumentException>(() => sp.GetRequiredService<IChatClient>());
    }

    private sealed class DualAdapter : IChatProviderAdapter
    {
        public string Name => "dual";

        public bool AppliesTo(ChatClientMetadata? metadata) => false;

        public bool TrustsAdditionalProperty(string key) => false;

        public bool TrustsRawRepresentationFactory(ChatOptions options) => false;

        public void Contribute(ChatRequestView request, IFingerprintWriter writer) => writer.WriteString("v", "1");
    }
}
