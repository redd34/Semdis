using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Telemetry;

/// <summary>
/// Names of the telemetry the chat middleware emits. There are no exporters and no network calls; subscribe with <c>AddMeter("Semdis")</c> and <c>AddSource("Semdis")</c>.
/// By default no question text, vectors, credentials, tenant ids or fingerprint values appear in any log, metric tag or activity tag.
/// </summary>
public static class SemdisChatTelemetry
{
    /// <summary>The name of the <see cref="System.Diagnostics.Metrics.Meter"/> and the <see cref="System.Diagnostics.ActivitySource"/>.</summary>
    public const string SourceName = ChatConstants.Telemetry.Source.Name;

    internal static readonly string Version = typeof(SemdisChatTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? ChatConstants.Telemetry.Source.FallbackVersion;

    internal static readonly ActivitySource ActivitySource = new(SourceName, Version);

    internal static readonly Meter Meter = new(SourceName, Version);

    internal static readonly Counter<long> Requests = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.Requests, ChatConstants.Telemetry.Units.Request, ChatConstants.Telemetry.Descriptions.Requests);

    internal static readonly Counter<long> Tokens = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.Tokens, ChatConstants.Telemetry.Units.Token, ChatConstants.Telemetry.Descriptions.Tokens);

    // Not a tag on Tokens, which counts what was spent: a dashboard that sums it would count the savings as spending.
    internal static readonly Counter<long> SavedTokens = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.SavedTokens, ChatConstants.Telemetry.Units.Token, ChatConstants.Telemetry.Descriptions.SavedTokens);

    internal static readonly Histogram<double> ProviderDuration = Meter.CreateHistogram(
        ChatConstants.Telemetry.Metrics.ProviderDuration, ChatConstants.Telemetry.Units.Seconds, ChatConstants.Telemetry.Descriptions.ProviderDuration, advice: Advice(ChatConstants.Telemetry.Buckets.ProviderDuration));

    internal static readonly Histogram<double> OverheadDuration = Meter.CreateHistogram(
        ChatConstants.Telemetry.Metrics.OverheadDuration, ChatConstants.Telemetry.Units.Seconds, ChatConstants.Telemetry.Descriptions.OverheadDuration, advice: Advice(ChatConstants.Telemetry.Buckets.OverheadDuration));

    internal static readonly Histogram<double> LookupDuration = Meter.CreateHistogram(
        ChatConstants.Telemetry.Metrics.LookupDuration, ChatConstants.Telemetry.Units.Seconds, ChatConstants.Telemetry.Descriptions.LookupDuration, advice: Advice(ChatConstants.Telemetry.Buckets.LookupDuration));

    internal static readonly Histogram<double> EmbeddingDuration = Meter.CreateHistogram(
        ChatConstants.Telemetry.Metrics.EmbeddingDuration, ChatConstants.Telemetry.Units.Seconds, ChatConstants.Telemetry.Descriptions.EmbeddingDuration, advice: Advice(ChatConstants.Telemetry.Buckets.EmbeddingDuration));

    internal static readonly Histogram<double> Similarity = Meter.CreateHistogram(
        ChatConstants.Telemetry.Metrics.Similarity, ChatConstants.Telemetry.Units.One, ChatConstants.Telemetry.Descriptions.Similarity, advice: Advice(ChatConstants.Telemetry.Buckets.Similarity));

    internal static readonly Histogram<double> NearMissSimilarity = Meter.CreateHistogram(
        ChatConstants.Telemetry.Metrics.NearMissSimilarity, ChatConstants.Telemetry.Units.One, ChatConstants.Telemetry.Descriptions.NearMissSimilarity, advice: Advice(ChatConstants.Telemetry.Buckets.NearMissSimilarity));

    internal static readonly Counter<long> Admissions = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.Admissions, ChatConstants.Telemetry.Units.Entry, ChatConstants.Telemetry.Descriptions.Admissions);

    internal static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.Fallbacks, ChatConstants.Telemetry.Units.Event, ChatConstants.Telemetry.Descriptions.Fallbacks);

    internal static readonly Counter<long> ProviderErrors = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.ProviderErrors, ChatConstants.Telemetry.Units.Error, ChatConstants.Telemetry.Descriptions.ProviderErrors);

    internal static readonly Counter<long> ObserverErrors = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.ObserverErrors, ChatConstants.Telemetry.Units.Error, ChatConstants.Telemetry.Descriptions.ObserverErrors);

    internal static readonly Counter<long> ReloadFailures = Meter.CreateCounter<long>(ChatConstants.Telemetry.Metrics.ReloadFailures, ChatConstants.Telemetry.Units.Event, ChatConstants.Telemetry.Descriptions.ReloadFailures);

    private static readonly ConditionalWeakTable<SemdisChatClient, object> s_clients = [];

    private static readonly ObservableGauge<int> s_modeGauge = Meter.CreateObservableGauge(ChatConstants.Telemetry.Metrics.Mode, ObserveModes, ChatConstants.Telemetry.Units.Mode, ChatConstants.Telemetry.Descriptions.Mode);

    internal static void Register(SemdisChatClient client) => s_clients.AddOrUpdate(client, string.Empty);

    internal static void Unregister(SemdisChatClient client) => s_clients.Remove(client);

    internal static void Touch() => _ = s_modeGauge;

    private static InstrumentAdvice<double> Advice(params double[] boundaries) => new() { HistogramBucketBoundaries = boundaries };

    private static IEnumerable<Measurement<int>> ObserveModes()
    {
        foreach (SemdisChatClient client in s_clients.Select(pair => pair.Key))
        {
            yield return new Measurement<int>((int)client.CurrentMode, new KeyValuePair<string, object?>(ChatTags.CacheName, client.CacheName));
        }
    }
}
