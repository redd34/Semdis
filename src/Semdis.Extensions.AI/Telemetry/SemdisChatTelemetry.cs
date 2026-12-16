using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Reflection;
using System.Runtime.CompilerServices;

namespace Semdis;

/// <summary>
/// Names of the telemetry the chat middleware emits. There are no exporters and no network calls; subscribe with <c>AddMeter("Semdis")</c> and <c>AddSource("Semdis")</c>.
/// By default no question text, vectors, credentials, tenant ids or fingerprint values appear in any log, metric tag or activity tag.
/// </summary>
public static class SemdisChatTelemetry
{
    /// <summary>The name of the <see cref="System.Diagnostics.Metrics.Meter"/> and the <see cref="System.Diagnostics.ActivitySource"/>.</summary>
    public const string SourceName = "Semdis";

    internal static readonly string Version = typeof(SemdisChatTelemetry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    internal static readonly ActivitySource ActivitySource = new(SourceName, Version);

    internal static readonly Meter Meter = new(SourceName, Version);

    internal static readonly Counter<long> Requests = Meter.CreateCounter<long>("semdis.chat.requests", "{request}", "Chat requests handled by the Semdis middleware.");

    internal static readonly Counter<long> Tokens = Meter.CreateCounter<long>("semdis.chat.tokens", "{token}", "Tokens of fresh provider responses, by would-be cache outcome.");

    internal static readonly Histogram<double> ProviderDuration = Meter.CreateHistogram<double>(
        "semdis.chat.provider.duration", "s", "Provider call duration.", advice: Advice(0.1, 0.25, 0.5, 1, 2, 5, 10, 30, 60));

    internal static readonly Histogram<double> OverheadDuration = Meter.CreateHistogram<double>(
        "semdis.chat.overhead.duration", "s", "Latency the middleware added to the caller.", advice: Advice(0.00005, 0.0001, 0.00025, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.05, 0.1, 0.25));

    internal static readonly Histogram<double> LookupDuration = Meter.CreateHistogram<double>(
        "semdis.chat.lookup.duration", "s", "Cache lookup duration.", advice: Advice(0.0001, 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1));

    internal static readonly Histogram<double> EmbeddingDuration = Meter.CreateHistogram<double>(
        "semdis.chat.embedding.duration", "s", "Question embedding duration.", advice: Advice(0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1, 2.5));

    internal static readonly Histogram<double> Similarity = Meter.CreateHistogram<double>(
        "semdis.chat.similarity", "1", "Similarity of semantic would-hits.", advice: Advice(0.80, 0.85, 0.88, 0.90, 0.92, 0.94, 0.96, 0.98, 0.99, 1.0));

    internal static readonly Counter<long> Admissions = Meter.CreateCounter<long>("semdis.chat.admissions", "{entry}", "Admission decisions.");

    internal static readonly Counter<long> Fallbacks = Meter.CreateCounter<long>("semdis.chat.fallbacks", "{event}", "Cache-side stages that fell back to the provider.");

    internal static readonly Counter<long> ProviderErrors = Meter.CreateCounter<long>("semdis.chat.provider.errors", "{error}", "Provider exceptions (propagated unchanged).");

    internal static readonly Counter<long> ObserverErrors = Meter.CreateCounter<long>("semdis.chat.observer.errors", "{error}", "Outcome observers that threw.");

    internal static readonly Counter<long> ReloadFailures = Meter.CreateCounter<long>("semdis.chat.config.reload.failures", "{event}", "Rejected options reloads; the last good options stay in force.");

    private static readonly ConditionalWeakTable<SemdisChatClient, object> s_clients = [];

    private static readonly ObservableGauge<int> s_modeGauge = Meter.CreateObservableGauge("semdis.chat.mode", ObserveModes, "{mode}", "Current mode per cache: 0 bypass, 1 observe.");

    internal static void Register(SemdisChatClient client) => s_clients.AddOrUpdate(client, string.Empty);

    internal static void Unregister(SemdisChatClient client) => s_clients.Remove(client);

    internal static void Touch() => _ = s_modeGauge;

    private static InstrumentAdvice<double> Advice(params double[] boundaries) => new() { HistogramBucketBoundaries = boundaries };

    private static IEnumerable<Measurement<int>> ObserveModes()
    {
        foreach (KeyValuePair<SemdisChatClient, object> pair in s_clients)
        {
            yield return new Measurement<int>((int)pair.Key.CurrentMode, new KeyValuePair<string, object?>(ChatTags.CacheName, pair.Key.CacheName));
        }
    }
}
