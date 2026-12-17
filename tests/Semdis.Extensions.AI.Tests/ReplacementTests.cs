using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Semdis.Extensions.AI.Registration;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

/// <summary>A replacement registered before <c>AddSemdisChat</c> must be the one actually used.</summary>
public sealed class ReplacementTests
{
    [Fact]
    public async Task A_Replacement_IChatProbeRunner_Registered_Before_AddSemdisChat_Runs_The_Probe()
    {
        var runner = new RecordingProbeRunner();
        var inner = new CountingChatClient();
        var services = new ServiceCollection();
        services.AddSingleton<IChatProbeRunner>(runner);
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        services.AddSemdis().ConfigureDefaults(o => o.SimilarityThreshold = 0.9f).AddCache("faq");
        services.AddSemdisChat("faq", configure: chat => chat.UseSingleTenantScope("public", "kb-1"));
        services.AddChatClient(_ => inner).UseSemdis("faq");

        await using ServiceProvider sp = services.BuildServiceProvider();
        await sp.GetRequiredService<IChatClient>().GetResponseAsync([new ChatMessage(ChatRole.User, "how do i return an item")], new ChatOptions { Temperature = 0f }, TestContext.Current.CancellationToken);

        Assert.Same(runner, sp.GetRequiredService<IChatProbeRunner>());
        Assert.True(runner.Calls > 0, "the replacement probe runner was never called");
    }

    [Fact]
    public void A_Replacement_ISemdisChatRegistry_Registered_Before_AddSemdisChat_Receives_The_Names()
    {
        var registry = new RecordingRegistry();
        var services = new ServiceCollection();
        services.AddSingleton<ISemdisChatRegistry>(registry);
        services.AddSemdisChat("a");
        services.AddSemdisChat("b");

        Assert.Equal(["a", "b"], registry.Names);
        Assert.Single(services, d => d.ServiceType == typeof(ISemdisChatRegistry));
        using ServiceProvider sp = services.BuildServiceProvider();
        Assert.Same(registry, sp.GetRequiredService<ISemdisChatRegistry>());
    }

    [Fact]
    public void A_Replacement_ISemdisChatRegistration_Registered_Before_AddSemdisChat_Is_Fully_Wired()
    {
        IConfigurationRoot config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Semdis:Caches:faq:Chat:MaxTemperature"] = "0.3",
        }).Build();
        var registration = new RecordingRegistration(new SemdisChatBuilder("faq"));
        var registry = new RecordingRegistry();
        var services = new ServiceCollection();
        services.AddSingleton<ISemdisChatRegistry>(registry);
        services.AddKeyedSingleton<ISemdisChatRegistration>("faq", registration);
        services.AddSemdisChat("faq", config.GetSection("Semdis"), chat => chat.Configure(o => o.CaptureText = true));
        services.AddSemdisChat("faq");

        using ServiceProvider sp = services.BuildServiceProvider();
        SemdisChatOptions options = sp.GetRequiredService<IOptionsMonitor<SemdisChatOptions>>().Get("faq");

        Assert.Same(registration, sp.GetRequiredKeyedService<ISemdisChatRegistration>("faq"));
        Assert.True(registration.BuilderReads > 0, "the adopted registration's builder was never read");
        Assert.Equal(0.3f, options.MaxTemperature); // configuration is bound for the adopted registration
        Assert.True(options.CaptureText); // code recorded on the adopted builder is applied
        Assert.Equal(["faq"], registry.Names); // recorded once, even across two calls
        Assert.Single(services, d => d.ServiceType == typeof(IValidateOptions<SemdisChatStartupCheck>));
    }

    [Fact]
    public void A_Replacement_ISemdisChatRegistry_Registered_As_A_Type_Is_Rejected()
    {
        var services = new ServiceCollection();
        services.AddSingleton<ISemdisChatRegistry, RecordingRegistry>();

        Assert.Throws<InvalidOperationException>(() => services.AddSemdisChat("a"));
    }

    private sealed class RecordingRegistration(ISemdisChatBuilder builder) : ISemdisChatRegistration
    {
        private int _reads;

        public int BuilderReads => Volatile.Read(ref _reads);

        public ISemdisChatBuilder Builder
        {
            get
            {
                Interlocked.Increment(ref _reads);
                return builder;
            }
        }
    }

    private sealed class RecordingRegistry : ISemdisChatRegistry
    {
        public IList<string> Names { get; } = [];
    }

    private sealed class RecordingProbeRunner : IChatProbeRunner
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<ChatProbe> RunAsync(IChatRuntime rt, PreparedChatRequest p, CancellationToken probeToken, CancellationToken callerToken, bool yieldFirst = false)
        {
            Interlocked.Increment(ref _calls);
            return ChatProbeRunner.Default.RunAsync(rt, p, probeToken, callerToken, yieldFirst);
        }
    }
}
