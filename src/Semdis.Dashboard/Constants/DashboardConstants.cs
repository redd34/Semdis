using System.Text;

namespace Semdis.Dashboard.Constants;

/// <summary>Every constant of the Semdis.Dashboard package: limits, routes, headers, feed names, messages and log ids.</summary>
internal static class DashboardConstants
{
    /// <summary>Numeric limits.</summary>
    internal static class Limits
    {
        /// <summary>The most series the collector holds, over all instruments.</summary>
        internal const int MaxSeries = 2_000;

        /// <summary>The most instruments the collector holds, with or without series. Semdis itself has fewer than 50.</summary>
        internal const int MaxInstruments = 500;

        /// <summary>The most dropped series the collector tells apart. The reported number stops there.</summary>
        internal const int MaxDroppedSeriesCounted = 10_000;
    }

    /// <summary>Where the dashboard is served.</summary>
    internal static class Routes
    {
        internal const string DefaultPattern = "/semdis";
        internal const string Root = "";
        internal const string FeedPath = "/feed";
        internal const string LocalHost = "localhost";
        internal const string LocalHostSuffix = ".localhost";
    }

    /// <summary>The parts of the page, embedded in the assembly.</summary>
    internal static class Page
    {
        internal const string Html = "Semdis.Dashboard.Page.dashboard.html";
        internal const string Styles = "Semdis.Dashboard.Page.dashboard.css";
        internal const string Script = "Semdis.Dashboard.Page.dashboard.js";
        internal const string StylesPlaceholder = "{{styles}}";
        internal const string ScriptPlaceholder = "{{script}}";
    }

    /// <summary>Response headers and content types.</summary>
    internal static class Headers
    {
        internal const string FetchSite = "Sec-Fetch-Site";
        internal const string FetchSiteNone = "none";
        internal const string HtmlContentType = "text/html; charset=utf-8";
        internal const string JsonContentType = "application/json; charset=utf-8";
        internal const string NoStore = "no-store";
        internal const string NoSniff = "nosniff";
        internal const string NoReferrer = "no-referrer";
        internal const string ReferrerPolicy = "Referrer-Policy";
        internal const string ResourcePolicy = "Cross-Origin-Resource-Policy";
        internal const string SameOrigin = "same-origin";

        /// <summary>Composite format for the policy of the page: the SHA-256 of its script, then of its styles. Nothing else may run or load.</summary>
        internal static readonly CompositeFormat PagePolicy = CompositeFormat.Parse("default-src 'none'; script-src 'sha256-{0}'; style-src 'sha256-{1}'; connect-src 'self'; img-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'");

        internal const string FeedPolicy = "default-src 'none'; frame-ancestors 'none'";
    }

    /// <summary>Property names and values of the JSON feed.</summary>
    internal static class Feed
    {
        /// <summary>Goes up only for a breaking change. A new field is not one.</summary>
        internal const int SchemaVersion = 1;

        internal const string Schema = "schema";
        internal const string Instance = "instance";
        internal const string Id = "id";
        internal const string StartedAt = "startedAt";
        internal const string SemdisVersion = "semdisVersion";
        internal const string Runtime = "runtime";
        internal const string Architecture = "architecture";
        internal const string At = "at";
        internal const string DroppedSeries = "droppedSeries";
        internal const string Process = "process";
        internal const string HeapBytes = "heapBytes";
        internal const string WorkingSetBytes = "workingSetBytes";
        internal const string Metrics = "metrics";
        internal const string Name = "name";
        internal const string Kind = "kind";
        internal const string Unit = "unit";
        internal const string Series = "series";
        internal const string Tags = "tags";
        internal const string Value = "value";
        internal const string Count = "count";
        internal const string Sum = "sum";
        internal const string Bounds = "bounds";
        internal const string Counts = "counts";
        internal const string Counter = "counter";
        internal const string UpDownCounter = "updowncounter";
        internal const string Gauge = "gauge";
        internal const string Histogram = "histogram";
        internal const string True = "true";
        internal const string False = "false";
        internal const string GuidFormat = "N";
        internal const string UnknownVersion = "0.0.0";
        internal const char BuildMetadataSeparator = '+';
    }

    /// <summary>Histogram settings.</summary>
    internal static class Histograms
    {
        /// <summary>Used for a histogram that suggests no bucket boundaries: the OpenTelemetry defaults.</summary>
        internal static readonly double[] DefaultBounds =
        [
            0,
            5,
            10,
            25,
            50,
            75,
            100,
            250,
            500,
            750,
            1000,
            2500,
            5000,
            7500,
            10000,
        ];
    }

    /// <summary>Fixed exception messages.</summary>
    internal static class Messages
    {
        internal const string NotRegistered = "Call services.AddSemdisDashboard() before MapSemdisDashboard().";
        internal const string MissingResource = "The dashboard page is missing from the package: ";
    }

    /// <summary>The log category, event ids and message templates. Ids 3001-3099 are reserved.</summary>
    internal static class Logging
    {
        internal const string Category = "Semdis.Dashboard";
        internal const int NotMappedId = 3001;
        internal const int MappedId = 3002;
        internal const int GaugeFailedId = 3003;
        internal const string NotMapped = "The Semdis dashboard is not mapped because the environment is {Environment}, not Development. Set SemdisDashboardOptions.AllowOutsideDevelopment to map it anyway, and protect it with RequireAuthorization().";
        internal const string Mapped = "Semdis dashboard mapped at {Pattern}.";
        internal const string GaugeFailed = "A gauge on the Semdis meter threw {ExceptionType}. The dashboard shows the other metrics.";
    }
}
