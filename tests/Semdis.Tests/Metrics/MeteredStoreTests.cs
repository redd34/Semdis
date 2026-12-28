using System.Reflection;
using Semdis.Abstractions.Stores;
using Semdis.Telemetry;

namespace Semdis.Tests.Metrics;

/// <summary>What <see cref="MeteredStore"/> records for each call, and that it changes nothing about the call.</summary>
[Collection(MetricsGroup.Name)]
public sealed class MeteredStoreTests : IDisposable
{
    private const string Name = "metered";
    private static readonly CacheScope s_scope = StubStore.Entry.Scope;
    private static readonly CachedResponse s_response = new("answer");

    private readonly StubStore _inner = new();
    private readonly MetricReader _metrics = new();

    public static TheoryData<string, string> LookupOutcomes => new()
    {
        { "hit", "" },
        { "miss", "" },
        { "cancelled", nameof(OperationCanceledException) },
        { "error", nameof(TimeoutException) },
    };

    public static TheoryData<string, string> Writes => new()
    {
        { nameof(StoreStatus.Stored), "stored" },
        { nameof(StoreStatus.Replaced), "replaced" },
        { nameof(StoreStatus.RejectedTooLarge), "rejected_too_large" },
        { nameof(StoreStatus.RejectedStaleScope), "rejected_stale_scope" },
        { nameof(StoreStatus.RejectedByPolicy), "rejected_by_policy" },
        { nameof(StoreStatus.None), "error" },
    };

    private MeteredStore Store => new(_inner, Name, StoreCapabilities.Baseline);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _metrics.Dispose();

    [Theory]
    [MemberData(nameof(LookupOutcomes))]
    public async Task Lookups_Are_Counted_And_Timed_By_Stage_And_Result(string result, string exception)
    {
        _inner.LookupResult = result == "hit" ? CacheLookupResult.ExactHit(StubStore.Entry) : CacheLookupResult.Miss;
        Exception? thrown = FailWith(exception);

        Exception? exact = await Record.ExceptionAsync(async () => Assert.Equal(result == "hit", (await Store.FindExactAsync(s_scope, "q", Ct)).IsHit));
        Exception? semantic = await Record.ExceptionAsync(async () => Assert.Equal(result == "hit", (await Store.FindSimilarAsync(s_scope, new float[2], cancellationToken: Ct)).IsHit));

        Assert.Same(thrown, exact);
        Assert.Same(thrown, semantic);
        string[] errors = result == "error"
            ?
            [
                "semdis.cache.errors semdis.operation=exact;error.type=TimeoutException; 1",
                "semdis.cache.errors semdis.operation=semantic;error.type=TimeoutException; 1",
            ]
            : [];
        Assert.Equal(
            [
                .. errors,
                $"semdis.cache.lookup.duration semdis.stage=exact;semdis.result={result}; 1",
                $"semdis.cache.lookup.duration semdis.stage=semantic;semdis.result={result}; 1",
                $"semdis.cache.lookups semdis.stage=exact;semdis.result={result}; 1",
                $"semdis.cache.lookups semdis.stage=semantic;semdis.result={result}; 1",
            ],
            _metrics.SeriesOf(Name));
    }

    // A caller can lower the threshold to see near misses. They must not raise the hit rate.
    [Theory]
    [InlineData(0.9f, "hit")]
    [InlineData(0.89f, "miss")]
    public async Task Candidates_Are_One_Semantic_Lookup_And_A_Near_Miss_Is_No_Hit(float similarity, string result)
    {
        _inner.LookupResult = CacheLookupResult.SemanticHit(StubStore.Entry, similarity);

        Assert.Single(await Store.FindCandidatesAsync(s_scope, new float[2], 3, 0.5f, Ct));

        Assert.Equal(
            [$"semdis.cache.lookup.duration semdis.stage=semantic;semdis.result={result}; 1", $"semdis.cache.lookups semdis.stage=semantic;semdis.result={result}; 1"],
            _metrics.SeriesOf(Name));
    }

    [Fact]
    public async Task The_Limit_An_Answer_Is_Over_Is_Counted()
    {
        _inner.WriteResult = StoreResult.RejectedTooLarge(10) with { Reason = "source_count" };

        await Store.TryStoreAsync(s_scope, "q", s_response, new float[2], cancellationToken: Ct);
        _inner.WriteResult = StoreResult.RejectedTooLarge(10) with { Reason = "text of a store of someone else" };
        await Store.TryStoreAsync(s_scope, "q", s_response, new float[2], cancellationToken: Ct);
        _inner.WriteResult = StoreResult.RejectedByPolicy("source_count"); // a code of the application that happens to be the same
        await Store.TryStoreAsync(s_scope, "q", s_response, new float[2], cancellationToken: Ct);

        Assert.Contains("semdis.cache.writes semdis.result=rejected_too_large;semdis.reason=source_count; 1", _metrics.SeriesOf(Name));
        Assert.Contains("semdis.cache.writes semdis.result=rejected_too_large; 1", _metrics.SeriesOf(Name));
        Assert.Contains("semdis.cache.writes semdis.result=rejected_by_policy; 1", _metrics.SeriesOf(Name));
    }

    [Theory]
    [MemberData(nameof(Writes))]
    public async Task TryStore_Records_Its_Status(string status, string result)
    {
        _inner.WriteResult = Enum.Parse<StoreStatus>(status) switch
        {
            StoreStatus.Stored => StoreResult.Stored(StubStore.Entry),
            StoreStatus.Replaced => StoreResult.Replaced(StubStore.Entry),
            StoreStatus.RejectedTooLarge => StoreResult.RejectedTooLarge(10),
            StoreStatus.RejectedStaleScope => StoreResult.RejectedStaleScope(),
            StoreStatus.RejectedByPolicy => StoreResult.RejectedByPolicy("a code of the application, which could be anything"),
            _ => default,
        };

        StoreResult actual = await Store.TryStoreAsync(s_scope, "q", s_response, new float[2], cancellationToken: Ct);

        Assert.Equal(_inner.WriteResult.Status, actual.Status);
        Assert.Equal([$"semdis.cache.write.duration semdis.result={result}; 1", $"semdis.cache.writes semdis.result={result}; 1"], _metrics.SeriesOf(Name));
    }

    [Theory]
    [InlineData("", "stored", false)]
    [InlineData(nameof(CacheEntryTooLargeException), "rejected_too_large", false)]
    [InlineData(nameof(CacheEntryRefusedException), "rejected_by_policy", false)]
    [InlineData(nameof(OperationCanceledException), "cancelled", false)]
    [InlineData(nameof(TimeoutException), "error", true)]
    public async Task Store_Records_The_Outcome_And_Passes_Exceptions_On(string exception, string result, bool isError)
    {
        Exception? thrown = FailWith(exception);

        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.StoreAsync(s_scope, "q", s_response, new float[2], cancellationToken: Ct)));
        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.TryStoreAsync(s_scope, "q", s_response, new float[2], cancellationToken: Ct)));

        string[] errors = isError ? ["semdis.cache.errors semdis.operation=write;error.type=TimeoutException; 2"] : [];
        Assert.Equal([.. errors, $"semdis.cache.write.duration semdis.result={result}; 2", $"semdis.cache.writes semdis.result={result}; 2"], _metrics.SeriesOf(Name));
    }

    [Fact]
    public async Task Removals_Count_Entries_By_Reason_And_Skip_Zero()
    {
        await Remove(Store);
        Assert.Empty(_metrics.SeriesOf(Name));

        _inner.Removed = 4;
        await Remove(Store);

        Assert.Equal(
            [
                "semdis.cache.removals semdis.reason=entry; 1",
                "semdis.cache.removals semdis.reason=expired; 4",
                "semdis.cache.removals semdis.reason=scope; 4",
                "semdis.cache.removals semdis.reason=tag; 4",
                "semdis.cache.removals semdis.reason=tenant; 4",
            ],
            _metrics.SeriesOf(Name));

        static async Task Remove(MeteredStore store)
        {
            await store.RemoveAsync(s_scope, Guid.NewGuid(), Ct);
            await store.RemoveScopeAsync(s_scope, Ct);
            await store.RemoveTenantAsync("contoso", Ct);
            await store.RemoveByTagAsync(s_scope, "t", Ct);
            await store.CompactAsync(Ct);
        }
    }

    // The scope version is the first store call of a request: with the database down it fails and no lookup ever runs.
    [Theory]
    [InlineData(nameof(TimeoutException), true)]
    [InlineData(nameof(OperationCanceledException), false)]
    public async Task Failures_Outside_Lookups_And_Writes_Count_As_Errors_By_Operation(string exception, bool isError)
    {
        Exception? thrown = FailWith(exception);

        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.GetScopeVersionAsync(s_scope, Ct)));
        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.RemoveAsync(s_scope, Guid.NewGuid(), Ct)));
        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.RemoveScopeAsync(s_scope, Ct)));
        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.RemoveTenantAsync("contoso", Ct)));
        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.RemoveByTagAsync(s_scope, "t", Ct)));
        Assert.Same(thrown, await Record.ExceptionAsync(async () => await Store.CompactAsync(Ct)));

        string[] expected = isError
            ?
            [
                "semdis.cache.errors semdis.operation=compact;error.type=TimeoutException; 1",
                "semdis.cache.errors semdis.operation=remove;error.type=TimeoutException; 4",
                "semdis.cache.errors semdis.operation=version;error.type=TimeoutException; 1",
            ]
            : [];
        Assert.Equal(expected, _metrics.SeriesOf(Name));
    }

    [Fact]
    public async Task A_Call_That_Completes_Later_Is_Recorded_When_It_Completes()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _inner.Behaviour = () => new ValueTask(gate.Task);

        ValueTask<CacheLookupResult> pending = Store.FindExactAsync(s_scope, "q", Ct);
        Assert.Empty(_metrics.SeriesOf(Name));
        gate.SetResult();
        await pending;

        Assert.Contains("semdis.cache.lookups semdis.stage=exact;semdis.result=miss; 1", _metrics.SeriesOf(Name));
    }

    // A member with a default body on ISemdisStore would otherwise silently skip the real store.
    [Fact]
    public void Every_Store_Member_Is_Forwarded_By_MeteredStore_Itself()
    {
        InterfaceMapping map = typeof(MeteredStore).GetInterfaceMap(typeof(ISemdisStore));

        Assert.All(map.TargetMethods, m => Assert.Equal(typeof(MeteredStore), m.DeclaringType));
    }

    private Exception? FailWith(string exception)
    {
        Exception? thrown = exception switch
        {
            "" => null,
            nameof(TimeoutException) => new TimeoutException(),
            nameof(OperationCanceledException) => new OperationCanceledException(),
            nameof(CacheEntryRefusedException) => new CacheEntryRefusedException(),
            _ => new CacheEntryTooLargeException(2, 1),
        };
        if (thrown is not null)
        {
            _inner.Behaviour = () => ValueTask.FromException(thrown);
        }

        return thrown;
    }
}
