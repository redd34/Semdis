using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;

namespace Semdis.Extensions.AI.Tests;

public sealed class TelemetryTests
{
    private const string Q = "how do i return an item";

    [Fact]
    public async Task Metric_names_units_and_tag_keys_match_the_contract()
    {
        using var rig = Rig.Create();
        var instruments = new Dictionary<string, (string? Unit, string Type)>(StringComparer.Ordinal);
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, _) =>
        {
            if (instrument.Meter.Name == "Semdis")
            {
                instruments[instrument.Name] = (instrument.Unit, instrument.GetType().Name);
            }
        };
        listener.Start();

        await rig.SendAsync(Q);
        await rig.SendAsync(Q);
        await rig.SendAsync("return an item how do i");
        rig.Embedder.Throw = new InvalidOperationException("x");
        await rig.SendAsync("something else");

        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["semdis.chat.requests"] = "{request}",
            ["semdis.chat.tokens"] = "{token}",
            ["semdis.chat.saved.tokens"] = "{token}",
            ["semdis.chat.provider.duration"] = "s",
            ["semdis.chat.overhead.duration"] = "s",
            ["semdis.chat.lookup.duration"] = "s",
            ["semdis.chat.embedding.duration"] = "s",
            ["semdis.chat.similarity"] = "1",
            ["semdis.chat.near_miss.similarity"] = "1",
            ["semdis.chat.admissions"] = "{entry}",
            ["semdis.chat.fallbacks"] = "{event}",
            ["semdis.chat.provider.errors"] = "{error}",
            ["semdis.chat.observer.errors"] = "{error}",
            ["semdis.chat.config.reload.failures"] = "{event}",
            ["semdis.chat.mode"] = "{mode}",
        };
        foreach ((string name, string unit) in expected)
        {
            Assert.Contains(name, instruments.Keys);
            Assert.Equal(unit, instruments[name].Unit);
        }

        Assert.Contains("Histogram", instruments["semdis.chat.similarity"].Type, StringComparison.Ordinal);
        Assert.Contains("ObservableGauge", instruments["semdis.chat.mode"].Type, StringComparison.Ordinal);
        Measure request = rig.Metrics.Of("semdis.chat.requests").First();
        Assert.Equal(["semdis.cache.name", "semdis.match", "semdis.mode", "semdis.outcome", "semdis.streaming"], request.Tags.Keys.Order(StringComparer.Ordinal));
        Assert.True(rig.Metrics.Of("semdis.chat.similarity").Any());
        Assert.Contains(rig.Metrics.Of("semdis.chat.lookup.duration"), m => m.Tag(ChatTags.Stage) == "semantic");
        Assert.True(rig.Metrics.Of("semdis.chat.embedding.duration").Any());
    }

    [Fact]
    public async Task Savings_are_visible_as_tokens_of_would_hits()
    {
        using var rig = Rig.Create();
        rig.Inner.Respond = _ => new ChatResponse(new ChatMessage(ChatRole.Assistant, "a")) { FinishReason = ChatFinishReason.Stop, Usage = new UsageDetails { InputTokenCount = 100, OutputTokenCount = 40 } };

        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Equal(100.0, rig.Metrics.Sum("semdis.chat.tokens", (ChatTags.Outcome, "would_hit"), (ChatTags.TokenType, "input")));
        Assert.Equal(40.0, rig.Metrics.Sum("semdis.chat.tokens", (ChatTags.Outcome, "would_hit"), (ChatTags.TokenType, "output")));
        Assert.Equal(40L, rig.Observer.Outcomes[1].OutputTokens);
    }

    [Fact]
    public async Task Mode_gauge_reports_the_current_mode_per_cache()
    {
        using var rig = Rig.Create();

        rig.Metrics.Poll();
        Assert.Equal(1.0, rig.Metrics.Of("semdis.chat.mode").Last().Value);
        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Bypass }, rig.Name);
        rig.Metrics.Poll();

        Assert.Equal(0.0, rig.Metrics.Of("semdis.chat.mode").Last().Value);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Log_event_ids_levels_and_category_match_the_contract()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);
        await rig.SendAsync(Q);
        await rig.SendAsync(Q, Rig.Opts(0.9f));
        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Bypass }, rig.Name);

        var expectedLevels = new Dictionary<int, LogLevel>
        {
            [2001] = LogLevel.Debug,
            [2002] = LogLevel.Information,
            [2003] = LogLevel.Warning,
            [2004] = LogLevel.Debug,
            [2005] = LogLevel.Warning,
            [2006] = LogLevel.Warning,
            [2007] = LogLevel.Warning,
            [2008] = LogLevel.Warning,
            [2009] = LogLevel.Debug,
            [2010] = LogLevel.Warning,
            [2011] = LogLevel.Warning,
            [2012] = LogLevel.Debug,
            [2013] = LogLevel.Debug,
            [2014] = LogLevel.Information,
            [2015] = LogLevel.Warning,
            [2016] = LogLevel.Warning,
            [2017] = LogLevel.Warning,
        };
        var records = rig.Logs.GetSnapshot();
        Assert.Contains(records, r => r.Id.Id == 2014);
        Assert.Contains(records, r => r.Id.Id == 2001);
        Assert.Contains(records, r => r.Id.Id == 2004);
        Assert.Contains(records, r => r.Id.Id == 2002);
        Assert.All(records, r =>
        {
            Assert.Equal("Semdis.Chat", r.Category);
            Assert.Equal(expectedLevels[r.Id.Id], r.Level);
        });
    }

    [Fact]
    public async Task Provider_unknown_is_logged_once_with_the_remedy()
    {
        using var rig = Rig.Create();
        rig.Inner.Metadata = null;

        await rig.SendAsync(Q);
        await rig.SendAsync(Q);

        Assert.Single(rig.Logs.GetSnapshot(), r => r.Id.Id == 2016);
        Assert.Equal(2.0, rig.Metrics.Sum("semdis.chat.requests", (ChatTags.BypassReason, "provider_unknown")));
    }

    [Fact]
    public async Task Activity_has_children_tags_and_no_activity_for_mode_bypass()
    {
        using var rig = Rig.Create();
        await rig.SendAsync(Q);

        Activity parent = Assert.Single(rig.Activities.Stopped, a => a.OperationName == "semdis.chat");
        string[] children = [.. rig.Activities.Stopped.Where(a => a.ParentId == parent.Id).Select(a => a.OperationName).Order(StringComparer.Ordinal)];
        Assert.Equal(["semdis.cache.admit", "semdis.cache.lookup", "semdis.embed", "semdis.scope.resolve"], children.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
        Assert.Equal("would_miss", parent.GetTagItem("semdis.outcome"));
        Assert.Equal("observe", parent.GetTagItem("semdis.mode"));
        Assert.Equal("stored", parent.GetTagItem("semdis.admission.result"));
        Assert.Equal(ActivityStatusCode.Unset, parent.Status);

        rig.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Bypass }, rig.Name);
        int before = rig.Activities.Stopped.Count;
        await rig.SendAsync(Q);
        Assert.Equal(before, rig.Activities.Stopped.Count);
    }

    [Fact]
    public async Task Cache_fallback_is_an_activity_event_not_an_error_status()
    {
        using var rig = Rig.Create();
        rig.Embedder.Throw = new InvalidOperationException("x");

        await rig.SendAsync(Q);

        Activity parent = Assert.Single(rig.Activities.Stopped, a => a.OperationName == "semdis.chat");
        Assert.Equal(ActivityStatusCode.Unset, parent.Status);
        Assert.Contains(parent.Events, e => e.Name == "semdis.stage_failed");
        Assert.Equal("embedding", parent.GetTagItem("semdis.fallback.stage"));
    }

    [Fact]
    public async Task Activity_not_created_without_listener()
    {
        using var rig = Rig.Create();
        rig.Activities.Dispose();
        Assert.False(SemdisChatTelemetry.ActivitySource.HasListeners());

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Same(rig.Inner.LastResponse, response);
        Assert.Null(Activity.Current);
    }
}
