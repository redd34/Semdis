using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Semdis.Extensions.AI.Tests;

public sealed class DependencyInjectionTests
{
    private const string Q = "how do i return an item";

    private static IConfigurationRoot Config(Dictionary<string, string?>? values = null) =>
        new ConfigurationBuilder().AddInMemoryCollection(values ?? []).Build();

    private static ServiceCollection Services(IConfiguration config, CountingChatClient inner, Action<ISemdisBuilder>? caches = null, params string[] names)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        ISemdisBuilder builder = services.AddSemdis(config.GetSection("Semdis")).ConfigureDefaults(o => o.SimilarityThreshold = 0.9f);
        foreach (string name in names.Length == 0 ? ["faq"] : names)
        {
            builder.AddCache(name);
        }

        caches?.Invoke(builder);
        _ = inner;
        return services;
    }

    private static List<ChatMessage> Ask() => [new ChatMessage(ChatRole.User, Q)];

    [Fact]
    public async Task AddChatClient_UseSemdis_resolves_and_disposes_cleanly()
    {
        var inner = new CountingChatClient();
        var observer = new RecordingObserver();
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, inner);
        services.AddSingleton<ISemdisChatObserver>(observer);
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => inner).UseSemdis("faq");

        ChatResponse response;
        await using (ServiceProvider sp = services.BuildServiceProvider(validateScopes: true))
        {
            IChatClient client = sp.GetRequiredService<IChatClient>();
            response = await client.GetResponseAsync(Ask(), new ChatOptions { Temperature = 0f }, TestContext.Current.CancellationToken);
            Assert.NotNull(client.GetService<SemdisChatClient>());
        }

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(ChatOutcomeKind.WouldMiss, observer.Single.Kind);
        Assert.True(inner.Disposed);
    }

    [Fact]
    public void Options_bind_from_Semdis_Caches_name_Chat_with_Defaults_layering()
    {
        IConfigurationRoot config = Config(new Dictionary<string, string?>
        {
            ["Semdis:Defaults:Chat:MaxTemperature"] = "0.5",
            ["Semdis:Defaults:Chat:Timeouts:Embedding"] = "00:00:00.200",
            ["Semdis:Defaults:Chat:CaptureText"] = "true",
            ["Semdis:Caches:faq:Chat:MaxTemperature"] = "0.3",
            ["Semdis:Caches:faq:Chat:UnsetTemperature"] = "Allow",
            ["Semdis:Caches:faq:Chat:Bypass:Tools"] = "false",
            ["Semdis:Caches:faq:Chat:TrustedAdditionalProperties:0"] = "tier",
        });
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.Configure(o => o.CaptureText = false));
        using ServiceProvider sp = services.BuildServiceProvider();

        SemdisChatOptions options = sp.GetRequiredService<IOptionsMonitor<SemdisChatOptions>>().Get("faq");

        Assert.Equal(0.3f, options.MaxTemperature); // the cache layer wins over the defaults layer
        Assert.Equal(TimeSpan.FromMilliseconds(200), options.Timeouts.Embedding); // defaults flow through
        Assert.Equal(UnsetTemperaturePolicy.Allow, options.UnsetTemperature);
        Assert.False(options.Bypass.Tools);
        Assert.False(options.CaptureText); // code runs last
        Assert.Contains("tier", options.TrustedAdditionalProperties);
        Assert.Equal(SemdisChatMode.Observe, options.Mode);
    }

    [Fact]
    public async Task Mode_switch_reload_via_reloadable_configuration()
    {
        var inner = new CountingChatClient();
        var observer = new RecordingObserver();
        IConfigurationRoot config = Config(new Dictionary<string, string?> { ["Semdis:Caches:faq:Chat:Mode"] = "Observe" });
        ServiceCollection services = Services(config, inner);
        services.AddSingleton<ISemdisChatObserver>(observer);
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        await using ServiceProvider sp = services.BuildServiceProvider();
        IChatClient client = sp.GetRequiredService<IChatClient>();
        var options = new ChatOptions { Temperature = 0f };

        await client.GetResponseAsync(Ask(), options, TestContext.Current.CancellationToken);
        config["Semdis:Caches:faq:Chat:Mode"] = "Bypass";
        config.Reload();
        await client.GetResponseAsync(Ask(), options, TestContext.Current.CancellationToken);
        config["Semdis:Caches:faq:Chat:Mode"] = "Observe";
        config.Reload();
        await client.GetResponseAsync(Ask(), options, TestContext.Current.CancellationToken);

        Assert.Equal(3, inner.Calls);
        Assert.Equal(2, observer.Outcomes.Count); // the middle request ran in Bypass
        // A bad reload ("Turbo" is not a mode) keeps the last good options.
        config["Semdis:Caches:faq:Chat:Mode"] = "Turbo";
        config.Reload();
        await client.GetResponseAsync(Ask(), options, TestContext.Current.CancellationToken);
        Assert.Equal(3, observer.Outcomes.Count);
    }

    [Theory]
    [InlineData("Mode", "Turbo")]
    [InlineData("ReplayChunkChars", "0")]
    [InlineData("Timeouts:Verifier", "00:01:00")]
    [InlineData("MaxTemperature", "5")]
    [InlineData("Timeouts:Embedding", "00:01:00")]
    [InlineData("MaxQuestionChars", "0")]
    [InlineData("Timeouts:ScopeResolution", "not-a-timespan")]
    public async Task Validation_rejects_bad_values_at_start(string key, string value)
    {
        IConfigurationRoot config = Config(new Dictionary<string, string?> { ["Semdis:Caches:faq:Chat:" + key] = value });
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        await using ServiceProvider sp = services.BuildServiceProvider();

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(async () => await sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("faq", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Serve_mode_binds_from_configuration_and_a_verifier_from_dependency_injection_is_used()
    {
        var inner = new CountingChatClient();
        var verifier = new ScriptedVerifier { Script = (_, _) => new ValueTask<Verification.ChatHitVerdict>(Verification.ChatHitVerdict.Reject("from_di")) };
        var observer = new RecordingObserver();
        IConfigurationRoot config = Config(new Dictionary<string, string?>
        {
            ["Semdis:Caches:faq:Chat:Mode"] = "Serve",
            ["Semdis:Caches:faq:Chat:ReplayChunkChars"] = "8",
            ["Semdis:Caches:faq:Chat:Timeouts:Verifier"] = "00:00:00.050",
        });
        ServiceCollection services = Services(config, inner);
        services.AddSingleton<ISemdisChatObserver>(observer);
        services.AddSingleton<IChatHitVerifier>(verifier);
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        await using ServiceProvider sp = services.BuildServiceProvider();
        SemdisChatOptions options = sp.GetRequiredService<IOptionsMonitor<SemdisChatOptions>>().Get("faq");
        IChatClient client = sp.GetRequiredService<IChatClient>();
        var chatOptions = new ChatOptions { Temperature = 0f };

        await client.GetResponseAsync(Ask(), chatOptions, TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Ask(), chatOptions, TestContext.Current.CancellationToken);

        Assert.Equal(SemdisChatMode.Serve, options.Mode);
        Assert.Equal(8, options.ReplayChunkChars);
        Assert.Equal(TimeSpan.FromMilliseconds(50), options.Timeouts.Verifier);
        Assert.Equal(1, verifier.Calls);
        Assert.Equal(2, inner.Calls); // the DI verifier rejected the hit
        Assert.Equal("from_di", observer.Outcomes[1].RejectionCode);
    }

    [Fact]
    public async Task Serve_similarity_threshold_binds_from_configuration()
    {
        IConfigurationRoot config = Config(new Dictionary<string, string?>
        {
            ["Semdis:Defaults:Chat:ServeSimilarityThreshold"] = "0.95",
            ["Semdis:Caches:faq:Chat:Mode"] = "Serve",
        });
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        await using ServiceProvider sp = services.BuildServiceProvider();

        SemdisChatOptions options = sp.GetRequiredService<IOptionsMonitor<SemdisChatOptions>>().Get("faq");

        Assert.Equal(0.95f, options.ServeSimilarityThreshold);
    }

    [Fact]
    public async Task Hit_verifier_set_on_the_builder_wins_over_the_one_in_dependency_injection()
    {
        var inner = new CountingChatClient();
        var fromBuilder = ScriptedVerifier.Accepting();
        var fromDi = ScriptedVerifier.Rejecting();
        IConfigurationRoot config = Config(new Dictionary<string, string?> { ["Semdis:Caches:faq:Chat:Mode"] = "Serve" });
        ServiceCollection services = Services(config, inner);
        services.AddSingleton<IChatHitVerifier>(fromDi);
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1").UseHitVerifier(fromBuilder));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        await using ServiceProvider sp = services.BuildServiceProvider();
        IChatClient client = sp.GetRequiredService<IChatClient>();
        var chatOptions = new ChatOptions { Temperature = 0f };

        await client.GetResponseAsync(Ask(), chatOptions, TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Ask(), chatOptions, TestContext.Current.CancellationToken);

        Assert.Equal(1, inner.Calls);
        Assert.Equal(1, fromBuilder.Calls);
        Assert.Equal(0, fromDi.Calls);
    }

    [Fact]
    public async Task Startup_validation_names_a_cache_that_does_not_exist()
    {
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("ghost", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        await using ServiceProvider sp = services.BuildServiceProvider();

        Exception ex = await Assert.ThrowsAnyAsync<Exception>(async () => await sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("ghost", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Startup_validation_passes_for_a_valid_registration()
    {
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        await using ServiceProvider sp = services.BuildServiceProvider();

        await sp.GetRequiredService<IAsyncStartupValidator>().ValidateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Two_caches_two_clients_independent_options()
    {
        var innerA = new CountingChatClient();
        var innerB = new CountingChatClient();
        var observerA = new RecordingObserver();
        var observerB = new RecordingObserver();
        IConfigurationRoot config = Config(new Dictionary<string, string?>
        {
            ["Semdis:Caches:a:Chat:Mode"] = "Bypass",
            ["Semdis:Caches:b:Chat:Mode"] = "Observe",
        });
        ServiceCollection services = Services(config, innerA, null, "a", "b");
        services.AddSemdisChat("a", config.GetSection("Semdis"), c => c.UseSingleTenantScope("public", "kb-1").AddObserver(observerA));
        services.AddSemdisChat("b", config.GetSection("Semdis"), c => c.UseSingleTenantScope("public", "kb-1").AddObserver(observerB));
        services.AddKeyedChatClient("a", _ => innerA).UseSemdis("a");
        services.AddKeyedChatClient("b", _ => innerB).UseSemdis("b");
        await using ServiceProvider sp = services.BuildServiceProvider();
        var options = new ChatOptions { Temperature = 0f };

        await sp.GetRequiredKeyedService<IChatClient>("a").GetResponseAsync(Ask(), options, TestContext.Current.CancellationToken);
        await sp.GetRequiredKeyedService<IChatClient>("b").GetResponseAsync(Ask(), options, TestContext.Current.CancellationToken);

        Assert.Empty(observerA.Outcomes);
        Assert.Single(observerB.Outcomes);
    }

    [Fact]
    public async Task Observers_from_DI_are_invoked()
    {
        var inner = new CountingChatClient();
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, inner);
        services.AddSemdisOutcomeObserver<StaticObserver>();
        services.AddSemdisOutcomeObserver<StaticObserver>(); // idempotent
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        await using ServiceProvider sp = services.BuildServiceProvider();
        new StaticObserver().OnOutcome(default); // also constructed by the container
        int before = StaticObserver.Count;

        await sp.GetRequiredService<IChatClient>().GetResponseAsync(Ask(), new ChatOptions { Temperature = 0f }, TestContext.Current.CancellationToken);

        Assert.Equal(before + 1, StaticObserver.Count);
    }

    [Fact]
    public async Task NonDi_UseSemdis_with_instance_works()
    {
        var inner = new CountingChatClient();
        ISemdisCache cache = SemdisCache.Create("nodi", b => b.Configure(o => o.SimilarityThreshold = 0.9f).UseEmbeddingGenerator(new FakeEmbeddingGenerator()));
        var observer = new RecordingObserver();
        using IChatClient client = new ChatClientBuilder(inner)
            .UseSemdis(cache, b => b.UseSingleTenantScope("public", "kb-1").AddObserver(observer).Configure(o => o.MaxTemperature = 0.4f))
            .Build();

        await client.GetResponseAsync(Ask(), new ChatOptions { Temperature = 0.3f }, TestContext.Current.CancellationToken);
        await client.GetResponseAsync(Ask(), new ChatOptions { Temperature = 0.3f }, TestContext.Current.CancellationToken);

        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.WouldHitExact], observer.Outcomes.Select(o => o.Kind));
    }

    [Fact]
    public void UseSemdis_on_missing_cache_fails_naming_the_cache()
    {
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddChatClient(_ => new CountingChatClient()).UseSemdis("nope");
        using ServiceProvider sp = services.BuildServiceProvider();

        Exception ex = Assert.ThrowsAny<Exception>(() => sp.GetRequiredService<IChatClient>());

        Assert.Contains("nope", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void UseSemdis_without_a_scope_resolver_fails_naming_the_cache()
    {
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("faq", config.GetSection("Semdis"));
        services.AddChatClient(_ => new CountingChatClient()).UseSemdis("faq");
        using ServiceProvider sp = services.BuildServiceProvider();

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IChatClient>());

        Assert.Contains("faq", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scope_resolver_comes_from_DI_when_not_set_explicitly()
    {
        var inner = new CountingChatClient();
        var resolver = new RecordingResolver();
        var observer = new RecordingObserver();
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, inner);
        services.AddSingleton<ISemdisChatScopeResolver>(resolver);
        services.AddSingleton<ISemdisChatObserver>(observer);
        services.AddSemdisChat("faq", config.GetSection("Semdis"));
        services.AddChatClient(_ => inner).UseSemdis("faq");
        await using ServiceProvider sp = services.BuildServiceProvider();

        await sp.GetRequiredService<IChatClient>().GetResponseAsync(Ask(), new ChatOptions { Temperature = 0f }, TestContext.Current.CancellationToken);

        Assert.Equal(1, resolver.Calls);
        Assert.Equal(ChatOutcomeKind.WouldMiss, observer.Single.Kind);
    }

    [Fact]
    public void AddSemdisChat_is_idempotent_per_cache_name()
    {
        IConfigurationRoot config = Config();
        ServiceCollection services = Services(config, new CountingChatClient());
        services.AddSemdisChat("faq", config.GetSection("Semdis"), c => c.UseSingleTenantScope("a", "b"));
        int count = services.Count;

        services.AddSemdisChat("faq", config.GetSection("Semdis"), c => c.Configure(o => o.CaptureText = true));

        Assert.Equal(count, services.Count);
        using ServiceProvider sp = services.BuildServiceProvider();
        Assert.True(sp.GetRequiredService<IOptionsMonitor<SemdisChatOptions>>().Get("faq").CaptureText);
    }

    private sealed class StaticObserver : ISemdisChatObserver
    {
        private static int s_count;

        public static int Count => Volatile.Read(ref s_count);

        public void OnOutcome(in ChatCacheOutcome outcome) => Interlocked.Increment(ref s_count);
    }
}
