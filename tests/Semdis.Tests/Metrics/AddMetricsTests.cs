using System.Diagnostics.Metrics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Stores;
using Semdis.InMemory;
using Semdis.Telemetry;

namespace Semdis.Tests.Metrics;

/// <summary>Store decorators in the composer, <c>AddMetrics()</c>, and what a cache built with it records.</summary>
[Collection(MetricsGroup.Name)]
public sealed class AddMetricsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ServiceProvider Build(Action<ISemdisBuilder> configure) => CoverageHelpers.Build(services =>
    {
        services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(new FakeEmbeddingGenerator());
        configure(services.AddSemdis().ConfigureDefaults(o =>
        {
            o.SimilarityThreshold = 0.99f;
            o.Limits.MaxEntries = 50;
        }));
    });

    private static ISemdisStore StoreOf(ServiceProvider services, string name) => ((SemdisCache)services.GetRequiredKeyedService<ISemdisCache>(name)).Store;

    [Fact]
    public void AddMetrics_Wraps_Every_Store_Once_However_Often_It_Is_Called()
    {
        using ServiceProvider services = Build(b => b.AddMetrics().AddCache("one").AddCache("two", c => c.UseStore(new RecordingStoreFactory())).AddMetrics());

        Assert.IsType<InMemoryStore>(Assert.IsType<MeteredStore>(StoreOf(services, "one")).Inner);
        Assert.IsType<InMemoryStore>(Assert.IsType<MeteredStore>(StoreOf(services, "two")).Inner);
    }

    [Fact]
    public void Decorators_Apply_In_Registration_Order_And_See_What_The_Store_Was_Made_From()
    {
        var inner = new TaggingDecorator();
        var outer = new TaggingDecorator();
        using ServiceProvider services = Build(b => b.AddCache("one").Services.AddSingleton<ISemdisStoreDecorator>(inner).AddSingleton<ISemdisStoreDecorator>(outer));

        ISemdisStore store = StoreOf(services, "one");

        Assert.Same(outer.Result, store);
        Assert.Same(inner.Result, outer.Given);
        Assert.IsType<InMemoryStore>(inner.Given);
        Assert.Equal("one", outer.Context!.CacheName);
        Assert.Equal(50, outer.Context.Settings.MaxEntries);
        Assert.True(outer.Capabilities.HasFlag(StoreCapabilities.SizeLimits));
    }

    [Fact]
    public void A_Decorator_That_Returns_Nothing_Fails_With_Its_Name()
    {
        using ServiceProvider services = Build(b => b.AddCache("one").Services.AddSingleton<ISemdisStoreDecorator>(new NullDecorator()));

        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() => StoreOf(services, "one"));
        Assert.Contains("'one'", error.Message, StringComparison.Ordinal);
        Assert.Contains(nameof(NullDecorator), error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_Cache_Records_Its_Traffic_Without_Any_Caller_Text()
    {
        using var metrics = new MetricReader();
        using ServiceProvider services = Build(b => b.AddMetrics().AddCache("private"));
        ISemdisCache cache = services.GetRequiredKeyedService<ISemdisCache>("private");

        for (int i = 0; i < 20; i++)
        {
            ISemdisScopedCache scoped = cache.ForScope(new SemdisScope
            {
                TenantId = $"SECRET-tenant-{i}",
                AuthorizationScope = $"SECRET-role-{i}",
                KnowledgeRevision = $"SECRET-revision-{i}",
                RequestContext = $"SECRET-context-{i}",
            });
            await scoped.GetAsync($"SECRET question {i}", Ct);
            await scoped.SetAsync($"SECRET question {i}", new CachedResponse($"SECRET answer {i}"), new CacheEntryOptions { Tags = [$"SECRET-tag-{i}"] }, Ct);
            await scoped.GetAsync($"SECRET question {i}", Ct);
        }

        metrics.ReadGauges();
        string[] series = metrics.SeriesOf("private");
        Assert.DoesNotContain(metrics.Totals.Keys, k => k.Contains("SECRET", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("semdis.cache.lookups semdis.stage=exact;semdis.result=hit; 20", series);
        Assert.Contains("semdis.cache.lookups semdis.stage=exact;semdis.result=miss; 20", series);
        Assert.Contains("semdis.cache.lookups semdis.stage=semantic;semdis.result=miss; 20", series);
        Assert.Contains("semdis.cache.writes semdis.result=stored; 20", series);
        Assert.Contains("semdis.cache.entries  20", series);
        Assert.Contains("semdis.cache.entries.limit  50", series);
        Assert.Equal(11, series.Length); // 20 scopes and questions, and still one series per tag combination
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Lookups_Allocate_Nothing(bool listening)
    {
#if DEBUG
        Assert.Skip("A Debug build allocates for every async method. CI runs Release.");
#endif
        using MeterListener? listener = listening ? CountingListener() : null;
        using ServiceProvider services = Build(b => b.AddMetrics().AddCache("allocations"));
        ISemdisStore store = StoreOf(services, "allocations");
        CacheScope scope = StubStore.Entry.Scope;
        ReadOnlyMemory<float> vector = new[] { 1f, 0f };
        await store.StoreAsync(scope, "question", new CachedResponse("answer"), vector, cancellationToken: Ct);
        for (int i = 0; i < 100; i++)
        {
            await Lookups();
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        await Lookups();

        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);

        async ValueTask Lookups()
        {
            Assert.True((await store.FindExactAsync(scope, "question", Ct)).IsHit);
            Assert.False((await store.FindExactAsync(scope, "other", Ct)).IsHit);
            Assert.True((await store.FindSimilarAsync(scope, vector, cancellationToken: Ct)).IsHit);
            await store.GetScopeVersionAsync(scope, Ct);
        }
    }

    private static MeterListener CountingListener()
    {
        var listener = new MeterListener
        {
            InstrumentPublished = static (instrument, self) =>
            {
                if (instrument.Meter.Name == SemdisCacheTelemetry.SourceName)
                {
                    self.EnableMeasurementEvents(instrument);
                }
            },
        };
        listener.SetMeasurementEventCallback<long>(static (_, _, _, _) => { });
        listener.SetMeasurementEventCallback<double>(static (_, _, _, _) => { });
        listener.Start();
        return listener;
    }

    private sealed class TaggingDecorator : ISemdisStoreDecorator
    {
        public StoreCreationContext? Context { get; private set; }

        public StoreCapabilities Capabilities { get; private set; }

        public ISemdisStore? Given { get; private set; }

        public ISemdisStore Result { get; } = new StubStore();

        public ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store)
        {
            (Context, Capabilities, Given) = (context, capabilities, store);
            return Result;
        }
    }

    private sealed class NullDecorator : ISemdisStoreDecorator
    {
        public ISemdisStore Decorate(StoreCreationContext context, StoreCapabilities capabilities, ISemdisStore store) => null!;
    }
}
