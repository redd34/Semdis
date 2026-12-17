using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.DependencyInjection;

namespace Semdis.Tests;

/// <summary>A replacement registered before <c>AddSemdis</c> must be the one every consumer actually uses.</summary>
public sealed class ReplacementTests
{
    [Fact]
    public async Task A_Replacement_ISemdisRegistrations_Registered_Before_AddSemdis_Is_Used_By_Every_Consumer()
    {
        var replacement = new RecordingRegistrations(new SemdisRegistrations(initialConfiguration: null));
        var services = new ServiceCollection();
        services.AddSingleton<ISemdisRegistrations>(replacement);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis().AddCache("faq", c => c.Configure(o => o.SimilarityThreshold = 0.9f));

        await using ServiceProvider sp = services.BuildServiceProvider(validateScopes: true);

        Assert.Same(replacement, sp.GetRequiredService<ISemdisRegistrations>());
        Assert.Equal(["faq"], replacement.AddedNames); // build-time writes went to the replacement
        replacement.Calls.Clear();

        ISemdisCache cache = sp.GetRequiredService<ISemdisCacheProvider>().GetCache("faq"); // provider -> TryGet; factory -> TryGet; options -> Configure
        Assert.Equal("faq", cache.Name);
        Assert.Contains("TryGet", replacement.Calls);
        Assert.Contains("Configure", replacement.Calls);
        Assert.Same(cache, sp.GetRequiredService<ISemdisCache>()); // unkeyed resolution goes through ISemdisCacheFactory -> replacement.Names
        Assert.Contains("Names", replacement.Calls);
    }

    [Fact]
    public void A_Second_AddSemdis_Reuses_The_Replacement()
    {
        var replacement = new RecordingRegistrations(new SemdisRegistrations(initialConfiguration: null));
        var services = new ServiceCollection();
        services.AddSingleton<ISemdisRegistrations>(replacement);
        services.AddSemdis().AddCache("a");
        services.AddSemdis().AddCache("b");

        Assert.Equal(["a", "b"], replacement.AddedNames);
        Assert.Single(services, d => d.ServiceType == typeof(ISemdisRegistrations));
    }

    [Fact]
    public void A_Replacement_Registered_As_A_Type_Is_Rejected_Because_AddSemdis_Writes_Before_The_Container_Exists()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISemdisRegistrations, SemdisRegistrations>(_ => new SemdisRegistrations(null));

        Assert.Throws<InvalidOperationException>(() => services.AddSemdis());
    }

    private sealed class RecordingRegistrations(ISemdisRegistrations inner) : ISemdisRegistrations
    {
        public List<string> Calls { get; } = [];

        public List<string> AddedNames { get; } = [];

        public IList<Action<SemdisCacheOptions>> DefaultActions => inner.DefaultActions;

        public IReadOnlyCollection<string> Names
        {
            get
            {
                Calls.Add("Names");
                return inner.Names;
            }
        }

        public void UseConfiguration(IConfiguration? other) => inner.UseConfiguration(other);

        public bool TryGet(string name, out IRegisteredCacheBuilder? builder)
        {
            Calls.Add("TryGet");
            return inner.TryGet(name, out builder);
        }

        public void Add(IRegisteredCacheBuilder builder)
        {
            AddedNames.Add(builder.Name);
            inner.Add(builder);
        }

        public void BindComponentSection<TOptions>(string cacheName, string sectionName, TOptions options)
            where TOptions : class => inner.BindComponentSection(cacheName, sectionName, options);

        public void Configure(SemdisCacheOptions options) => Configure(Options.DefaultName, options);

        public void Configure(string? name, SemdisCacheOptions options)
        {
            Calls.Add("Configure");
            inner.Configure(name, options);
        }
    }
}
