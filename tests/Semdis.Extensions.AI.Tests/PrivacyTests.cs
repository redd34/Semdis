using System.Diagnostics;
using System.Reflection;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Testing;

namespace Semdis.Extensions.AI.Tests;

public sealed class PrivacyTests
{
    private const string CanaryQuestion = "CANARY-QUESTION-7f3a";
    private const string CanaryTenant = "CANARY-TENANT-9c2b";
    private const string CanaryAuth = "CANARY-AUTH";
    private const string CanaryKey = "CANARY-APIKEY";

    private static readonly float[] s_sentinelVector = [0.31337f, 0.27182f, 0.14142f, 0.17320f, 0.22360f, 0.26457f, 0.28284f, 0.30000f];

    [Fact]
    public async Task Default_telemetry_never_contains_question_tenant_credentials_fingerprint_or_vectors()
    {
        using Rig rig = CreateRig(captureText: false);

        await RunMatrixAsync(rig);

        string[] forbidden = [CanaryQuestion, CanaryTenant, CanaryAuth, CanaryKey, rig.ScopeFor(CanaryQuestion + " asked", tenant: CanaryTenant, authorization: CanaryAuth).RequestContext, .. s_sentinelVector.Select(v => v.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        IReadOnlyList<string> everything = Harvest(rig);
        Assert.NotEmpty(everything);
        foreach (string text in everything)
        {
            foreach (string needle in forbidden)
            {
                Assert.DoesNotContain(needle, text, StringComparison.OrdinalIgnoreCase);
            }
        }

        // The outcome handed to observers carries no question text either (CaptureText is off).
        Assert.All(rig.Observer.Outcomes, o => Assert.Null(o.Question));
    }

    [Fact]
    public async Task Question_text_only_with_CaptureText()
    {
        using Rig rig = CreateRig(captureText: true, maxCaptured: 12);

        await RunMatrixAsync(rig);

        IReadOnlyList<string> everything = Harvest(rig);
        string truncated = CanaryQuestion[..12];
        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2013 && r.Message.Contains(truncated, StringComparison.Ordinal));
        Assert.Contains(rig.Activities.Stopped, a => a.Tags.Any(t => t.Key == "semdis.question" && t.Value == truncated));
        Assert.Contains(rig.Observer.Outcomes, o => o.Question == truncated);
        Assert.DoesNotContain(rig.Observer.Outcomes, o => o.Question is { Length: > 12 });
        Assert.DoesNotContain(rig.Metrics.All, m => m.Tags.Values.Any(v => v?.ToString()?.Contains("CANARY", StringComparison.Ordinal) == true));
        Assert.DoesNotContain(everything, text => text.Contains(CanaryTenant, StringComparison.Ordinal) || text.Contains(CanaryKey, StringComparison.Ordinal));
        Assert.DoesNotContain(rig.Logs.GetSnapshot(), r => r.Id.Id != 2013 && r.Id.Id != 2012 && r.Message.Contains(truncated, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_removal_handle_shows_the_entry_id_and_nothing_of_the_scope()
    {
        using Rig rig = CreateRig(captureText: false);
        await rig.SendAsync(CanaryQuestion + " asked");
        await rig.SendAsync(CanaryQuestion + " asked");

        ChatCacheOutcome stored = rig.Observer.Outcomes[0];
        ChatCacheOutcome hit = rig.Observer.Outcomes[1];
        object handle = hit.MatchedEntry!;

        Assert.Equal(hit.MatchedEntryId.ToString(), handle.ToString());
        Assert.Equal($$"""{"EntryId":"{{hit.MatchedEntryId}}"}""", System.Text.Json.JsonSerializer.Serialize(handle));
        string fingerprint = rig.ScopeFor(CanaryQuestion + " asked", tenant: CanaryTenant, authorization: CanaryAuth).RequestContext;
        foreach (string text in new[] { stored.ToString(), hit.ToString(), System.Text.Json.JsonSerializer.Serialize(stored), System.Text.Json.JsonSerializer.Serialize(hit) })
        {
            Assert.DoesNotContain(CanaryTenant, text, StringComparison.Ordinal);
            Assert.DoesNotContain(CanaryAuth, text, StringComparison.Ordinal);
            Assert.DoesNotContain(fingerprint, text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task The_matched_question_reaches_observers_only_never_logs_traces_or_metrics()
    {
        using Rig rig = CreateRig(captureText: false);
        await rig.SendAsync(CanaryQuestion + " asked"); // stored while nothing is captured
        rig.Options.Set(new SemdisChatOptions { CaptureText = true }, rig.Name);

        await rig.SendAsync("another wording"); // the sentinel vector is identical, so this is a semantic would-hit

        Assert.Equal(CanaryQuestion + " asked", rig.Observer.Outcomes[1].MatchedQuestion);
        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2013); // capture is really on
        string[] tags = [.. rig.Activities.Stopped.SelectMany(a => a.TagObjects).Select(t => Convert.ToString(t.Value, System.Globalization.CultureInfo.InvariantCulture)!)];
        Assert.DoesNotContain(Harvest(rig).Concat(tags), text => text.Contains(CanaryQuestion, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_question_of_a_near_miss_reaches_observers_only_and_only_with_CaptureText()
    {
        using Rig rig = CreateRig(captureText: false);
        await rig.SendAsync(CanaryQuestion + " asked"); // stored while nothing is captured
        rig.Embedder.FixedVector = [0.9f, 0.27182f, 0.14142f, 0.17320f, 0.22360f, 0.26457f, 0.28284f, 0.30000f]; // a similarity of 0.88 to the sentinel, below the threshold of 0.9
        rig.Options.Set(new SemdisChatOptions { NearMissFloor = 0.5f }, rig.Name);
        await rig.SendAsync("another wording");
        await rig.Store.RemoveAsync(rig.ScopeFor("another wording", tenant: CanaryTenant, authorization: CanaryAuth), rig.Observer.Outcomes[1].StoredEntry!.EntryId, TestContext.Current.CancellationToken);

        rig.Options.Set(new SemdisChatOptions { NearMissFloor = 0.5f, CaptureText = true }, rig.Name);
        await rig.SendAsync("another wording");

        Assert.NotNull(rig.Observer.Outcomes[1].NearMissSimilarity);
        Assert.Null(rig.Observer.Outcomes[1].NearMissQuestion);
        Assert.Equal(CanaryQuestion + " asked", rig.Observer.Outcomes[2].NearMissQuestion);
        Assert.DoesNotContain(Harvest(rig), text => text.Contains(CanaryQuestion, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_review_sample_reaches_observers_only_never_logs_traces_or_metrics()
    {
        using Rig rig = CreateRig(captureText: false);
        rig.Inner.Respond = n => new ChatResponse(new ChatMessage(ChatRole.Assistant, "CANARY-ANSWER " + n)) { FinishReason = ChatFinishReason.Stop };
        rig.Options.Set(new SemdisChatOptions { CaptureReviewSamples = true }, rig.Name);
        await rig.SendAsync(CanaryQuestion + " asked");

        await rig.SendAsync(CanaryQuestion + " asked again"); // the sentinel vector is identical, so this is a semantic would-hit

        Assert.Equal(("CANARY-ANSWER 2", "CANARY-ANSWER 1"), (rig.Observer.Outcomes[1].Review?.Answer, rig.Observer.Outcomes[1].Review?.MatchedAnswer));
        Assert.Null(rig.Observer.Outcomes[1].MatchedQuestion); // CaptureText is still off
        Assert.DoesNotContain(Harvest(rig), text => text.Contains("CANARY", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Warning_logs_have_exception_type_not_message()
    {
        using Rig rig = CreateRig(captureText: false);
        rig.Embedder.Throw = new InvalidOperationException("embedder failed for " + CanaryQuestion);

        await rig.SendAsync(CanaryQuestion + " why");

        FakeLogRecord warning = Assert.Single(rig.Logs.GetSnapshot(), r => r.Level == Microsoft.Extensions.Logging.LogLevel.Warning);
        Assert.Contains(nameof(InvalidOperationException), warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(CanaryQuestion, warning.Message, StringComparison.Ordinal);
        Assert.Null(warning.Exception);
    }

    [Fact]
    public async Task Failure_detail_with_exception_object_only_when_CaptureFailureDetail()
    {
        using Rig rig = CreateRig(captureText: false, failureDetail: true);
        rig.Embedder.Throw = new InvalidOperationException("embedder failed");

        await rig.SendAsync(CanaryQuestion + " why");

        Assert.Contains(rig.Logs.GetSnapshot(), r => r.Id.Id == 2012 && r.Exception is InvalidOperationException);
    }

    [Fact]
    public async Task Metric_tag_values_are_within_documented_enums_or_cache_name()
    {
        using Rig rig = CreateRig(captureText: false);
        await RunMatrixAsync(rig);

        var allowed = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            [ChatTags.Mode] = ["bypass", "observe"],
            [ChatTags.Outcome] = ["would_hit", "would_miss", "bypassed", "cache_unavailable"],
            [ChatTags.Match] = ["exact", "semantic", "none"],
            [ChatTags.Streaming] = ["True", "False"],
            [ChatTags.Stage] = ["scope", "exact", "semantic", "embedding", "admission", "probe", "eligibility", "fingerprint"],
            [ChatTags.Status] = ["ok", "timeout", "error"],
            [ChatTags.Reason] = ["timeout", "error"],
            [ChatTags.TokenType] = ["input", "output"],
        };
        string[] bypassReasons = [.. typeof(BypassReason).GetProperties(BindingFlags.Public | BindingFlags.Static).Select(p => ((BypassReason)p.GetValue(null)!).Code)];
        string[] admissionResults = [.. Enum.GetValues<ChatAdmissionResult>().Select(ChatTags.AdmissionName)];
        foreach (Measure m in rig.Metrics.All)
        {
            foreach ((string key, object? value) in m.Tags)
            {
                string text = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!;
                switch (key)
                {
                    case ChatTags.CacheName:
                        Assert.Equal(rig.Name, text);
                        break;
                    case ChatTags.BypassReason:
                        Assert.Contains(text, bypassReasons);
                        break;
                    case ChatTags.AdmissionResult:
                        Assert.Contains(text, admissionResults);
                        break;
                    case ChatTags.RequestModel:
                        Assert.Equal("model-a", text);
                        break;
                    case ChatTags.ErrorType:
                        Assert.EndsWith("Exception", text, StringComparison.Ordinal);
                        break;
                    default:
                        Assert.True(allowed.TryGetValue(key, out string[]? values), $"unexpected tag key {key}");
                        Assert.Contains(text, values);
                        break;
                }
            }
        }
    }

    [Fact]
    public void Outcome_struct_has_no_tenant_scope_fingerprint_or_vector_members()
    {
        string[] names = [.. typeof(ChatCacheOutcome).GetMembers(BindingFlags.Public | BindingFlags.Instance).Select(m => m.Name)];
        foreach (string forbidden in new[] { "Tenant", "Scope", "Fingerprint", "Vector", "Embedding", "Authorization", "Revision", "Answer", "Response" })
        {
            Assert.DoesNotContain(names, n => n.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void No_System_Net_Http_reference_and_no_exporter_references()
    {
        string[] references = [.. typeof(SemdisChatClient).Assembly.GetReferencedAssemblies().Select(a => a.Name ?? string.Empty)];
        Assert.DoesNotContain(references, r => r.StartsWith("System.Net.Http", StringComparison.Ordinal));
        Assert.DoesNotContain(references, r => r.Contains("OpenTelemetry", StringComparison.OrdinalIgnoreCase) || r.Contains("ApplicationInsights", StringComparison.OrdinalIgnoreCase));
    }

    private static Rig CreateRig(bool captureText, int maxCaptured = 256, bool failureDetail = false)
    {
        Rig rig = Rig.Create(o =>
        {
            o.CaptureText = captureText;
            o.CaptureFailureDetail = failureDetail;
            o.MaxCapturedChars = maxCaptured;
        });
        rig.Inner.Metadata = new ChatClientMetadata("test-provider", new Uri($"https://user:{CanaryKey}@api.example.test/v1?key={CanaryKey}"), "model-a");
        rig.Resolver.Resolve = (_, _) => new ValueTask<ChatScopeResolution>(ChatScopeResolution.Resolved(CanaryTenant, CanaryAuth, "rev-1"));
        rig.Embedder.FixedVector = s_sentinelVector;
        rig.Inner.Respond = n => new ChatResponse(new ChatMessage(ChatRole.Assistant, "plain answer " + n))
        {
            FinishReason = ChatFinishReason.Stop,
            Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 5 },
        };
        return rig;
    }

    private static async Task RunMatrixAsync(Rig rig)
    {
        await rig.SendAsync(CanaryQuestion + " asked"); // miss, stored
        await rig.SendAsync(CanaryQuestion + " asked"); // exact would-hit
        await rig.SendAsync(CanaryQuestion + " asked again"); // semantic would-hit (the sentinel vector is identical)
        await rig.SendAsync(CanaryQuestion + " asked", Rig.Opts(temperature: 0.9f)); // bypass
        await rig.StreamAsync(CanaryQuestion + " streamed"); // streaming
        rig.Embedder.Throw = new InvalidOperationException("embedder says " + CanaryQuestion + " " + CanaryTenant);
        await rig.SendAsync(CanaryQuestion + " fallback"); // cache fallback
        rig.Embedder.Throw = null;
        rig.Inner.Throw = new InvalidOperationException("provider says " + CanaryQuestion);
        await Assert.ThrowsAsync<InvalidOperationException>(() => rig.SendAsync(CanaryQuestion + " provider error"));
        rig.Inner.Throw = null;
        using var cts = new CancellationTokenSource();
        rig.Inner.BeforeResponse = async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.SendAsync(CanaryQuestion + " cancelled", cancellationToken: cts.Token));
        rig.Inner.BeforeResponse = null;
    }

    private static List<string> Harvest(Rig rig)
    {
        var all = new List<string>();
        foreach (FakeLogRecord record in rig.Logs.GetSnapshot())
        {
            all.Add(record.Message);
            all.Add(record.Category ?? string.Empty);
            foreach (KeyValuePair<string, string?> state in record.StructuredState ?? [])
            {
                all.Add(state.Key);
                all.Add(state.Value ?? string.Empty);
            }

            if (record.Exception is { } ex && record.Id.Id != 2012)
            {
                all.Add(ex.ToString());
            }
        }

        foreach (Measure m in rig.Metrics.All)
        {
            all.Add(m.Instrument);
            all.Add(m.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            foreach (KeyValuePair<string, object?> tag in m.Tags)
            {
                all.Add(tag.Key);
                all.Add(Convert.ToString(tag.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            }
        }

        foreach (Activity activity in rig.Activities.Stopped)
        {
            all.Add(activity.DisplayName);
            foreach (KeyValuePair<string, object?> tag in activity.TagObjects)
            {
                all.Add(tag.Key);
                all.Add(Convert.ToString(tag.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            }

            foreach (ActivityEvent e in activity.Events)
            {
                all.Add(e.Name);
                foreach (KeyValuePair<string, object?> tag in e.Tags)
                {
                    all.Add(Convert.ToString(tag.Value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                }
            }
        }

        return all;
    }
}
