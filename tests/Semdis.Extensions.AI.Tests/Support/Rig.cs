using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>One fully wired middleware over a real in-memory cache, with spies, a fake clock, logs, metrics and observers.</summary>
internal sealed class Rig : IDisposable
{
    private Rig(string name)
    {
        Name = name;
    }

    public string Name { get; }

    public CountingChatClient Inner { get; } = new();

    public SpyCache Cache { get; private set; } = null!;

    public SemdisChatClient Client { get; private set; } = null!;

    public FakeTimeProvider Time { get; } = new(new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

    public FakeLogCollector Logs { get; } = new();

    public MetricCapture Metrics { get; private set; } = null!;

    public ActivityCapture Activities { get; private set; } = null!;

    public RecordingObserver Observer { get; } = new();

    public RecordingResolver Resolver { get; } = new();

    public MutableOptionsMonitor Options { get; private set; } = null!;

    public SpyStore Store => Cache.Spy;

    public SpyEmbedder Embedder => Cache.SpyEmbedder;

    public static Rig Create(Action<SemdisChatOptions>? options = null, Action<Rig>? beforeBuild = null, bool opaque = false, Action<SemdisChatBuilder>? builder = null, Action<SemdisChatDependenciesBuilder>? deps = null, Action<SemdisCacheOptions>? cache = null, Action<ISemdisCacheBuilder>? store = null)
    {
        string name = "t" + Guid.NewGuid().ToString("N")[..10];
        var rig = new Rig(name);
        ISemdisCache real = SemdisCache.Create(name, b =>
        {
            b.Configure(o => { o.SimilarityThreshold = 0.9f; cache?.Invoke(o); }).UseEmbeddingGenerator(new FakeEmbeddingGenerator());
            store?.Invoke(b);
        });
        var engine = (ISemdisCacheEngine)real;
        rig.Cache = new SpyCache(real, new SpyStore(engine.Store), new SpyEmbedder(engine.Embedder));
        var opts = new SemdisChatOptions();
        options?.Invoke(opts);
        rig.Options = new MutableOptionsMonitor(opts);
        rig.Metrics = new MetricCapture(name);
        rig.Activities = new ActivityCapture(name);
        beforeBuild?.Invoke(rig);
        rig.Build(opaque, builder, deps);
        return rig;
    }

    public void Build(bool opaque = false, Action<SemdisChatBuilder>? builder = null, Action<SemdisChatDependenciesBuilder>? deps = null)
    {
        var d = new SemdisChatDependenciesBuilder(this);
        builder?.Invoke(d.Builder);
        deps?.Invoke(d);
        Client = new SemdisChatClient(Inner, opaque ? new OpaqueCache(Cache) : Cache, d.Create());
    }

    /// <summary>Rebuilds the cache scope the middleware uses for a request, so tests can look entries up in the engine directly.</summary>
    public CacheScope ScopeFor(string question, ChatOptions? options = null, string tenant = "tenant-A", string authorization = "auth-1", string revision = "rev-1")
    {
        var view = new ChatRequestView(Name, Ask(question).ToList(), options ?? Opts(), Inner.Metadata, isStreaming: false, Options.CurrentValue);
        Assert.True(new Sha256ChatRequestFingerprinter().TryCompute(view, Embedder.Identity, out ChatFingerprint fingerprint));
        return new SemdisScope { TenantId = tenant, AuthorizationScope = authorization, KnowledgeRevision = revision, RequestContext = fingerprint.Value }.Bind(Embedder.Identity);
    }

    /// <summary>Creates a rig in serve mode. Extra option changes are applied after the mode is set.</summary>
    public static Rig Serve(Action<SemdisChatOptions>? options = null, Action<Rig>? beforeBuild = null, Action<SemdisChatBuilder>? builder = null, Action<SemdisChatDependenciesBuilder>? deps = null, Action<SemdisCacheOptions>? cache = null, Action<ISemdisCacheBuilder>? store = null) =>
        Create(
            o =>
            {
                o.Mode = SemdisChatMode.Serve;
                options?.Invoke(o);
            },
            beforeBuild,
            opaque: false,
            builder,
            deps,
            cache,
            store);

    public static IList<ChatMessage> Ask(string question) => [new ChatMessage(ChatRole.User, question)];

    public static ChatOptions Opts(float? temperature = 0f, string? model = null) => new() { Temperature = temperature, ModelId = model };

    public Task<ChatResponse> SendAsync(string question, ChatOptions? options = null, CancellationToken? cancellationToken = null) =>
        Client.GetResponseAsync(Ask(question), options ?? Opts(), cancellationToken ?? TestContext.Current.CancellationToken);

    public async Task<List<ChatResponseUpdate>> StreamAsync(string question, ChatOptions? options = null, CancellationToken? cancellationToken = null)
    {
        var list = new List<ChatResponseUpdate>();
        await foreach (ChatResponseUpdate update in Client.GetStreamingResponseAsync(Ask(question), options ?? Opts(), cancellationToken ?? TestContext.Current.CancellationToken).ConfigureAwait(false))
        {
            list.Add(update);
        }

        return list;
    }

    public void Dispose()
    {
        Client.Dispose();
        Metrics.Dispose();
        Activities.Dispose();
    }
}

internal sealed class SemdisChatDependenciesBuilder(Rig rig)
{
    public SemdisChatBuilder Builder { get; } = new(rig.Name);

    public ISemdisChatScopeResolver? Resolver { get; set; }

    public IChatAdmissionPolicy? Admission { get; set; }

    public IChatEligibilityPolicy? Eligibility { get; set; }

    public IChatRequestFingerprinter? Fingerprinter { get; set; }

    public IChatHitVerifier? Verifier { get; set; }

    public IChatReplayFactory? Replay { get; set; }

    public IChatProbeRunner? ProbeRunner { get; set; }

    public List<ISemdisChatObserver> Observers { get; } = [rig.Observer];

    public SemdisChatDependencies Create()
    {
        Builder.UseScopeResolver(Resolver ?? rig.Resolver);
        SemdisChatDependencies built = Builder.Build(services: null, monitor: null, []);
        return new SemdisChatDependencies
        {
            Options = rig.Options,
            OptionsName = rig.Name,
            ScopeResolver = built.ScopeResolver,
            Eligibility = Eligibility ?? built.Eligibility,
            Fingerprinter = Fingerprinter ?? built.Fingerprinter,
            Admission = Admission ?? built.Admission,
            Observers = [.. Observers, .. built.Observers],
            LoggerFactory = new FakeLoggerFactory(rig.Logs),
            TimeProvider = rig.Time,
            Verifier = Verifier ?? built.Verifier,
            QuestionSelector = built.QuestionSelector,
            SourceProvider = built.SourceProvider,
            Replay = Replay ?? built.Replay,
            ProbeRunner = ProbeRunner ?? built.ProbeRunner,
        };
    }
}
