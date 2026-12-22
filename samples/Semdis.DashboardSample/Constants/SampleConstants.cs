using System.Text;

namespace Semdis.DashboardSample.Constants;

/// <summary>Every string and number the sample uses, in one place.</summary>
internal static class SampleConstants
{
    internal static class Caches
    {
        internal const string Faq = "faq";
        internal const string Search = "product-search";
        internal const string Chat = "assistant";
        internal const float Threshold = 0.9f;
        internal const int FaqMaxEntries = 400;
        internal const long FaqMaxBytes = 2 * 1024 * 1024;
        internal const int SearchMaxEntries = 5_000;
    }

    internal static class Scope
    {
        internal const string TenantId = "contoso";
        internal const string AuthorizationScope = "public";
        internal const string KnowledgeRevision = "kb-1";
        internal const string RequestContext = "dashboard-sample:v1";
    }

    internal static class Traffic
    {
        /// <summary>How many different questions there are. Low numbers are asked far more often than high ones.</summary>
        internal const int Topics = 1_500;

        /// <summary>The share of questions asked in other words, which only a semantic lookup can match.</summary>
        internal const double RewordedShare = 0.3;

        /// <summary>Pushes the choice of topic towards the popular ones.</summary>
        internal const double Skew = 3;

        internal const int MinDelayMilliseconds = 4;
        internal const int MaxDelayMilliseconds = 40;
        internal const int ChatDelayMilliseconds = 350;

        /// <summary>One in this many requests invalidates the scope by tag, as a content update would.</summary>
        internal const int InvalidateOneIn = 2_000;

        internal const string Tag = "contoso-content";
        internal static readonly CompositeFormat Question = CompositeFormat.Parse("How do I fix problem {0} in the billing portal?");
        internal static readonly CompositeFormat Reworded = CompositeFormat.Parse("Problem {0} in the billing portal, how do I fix it?");
        internal static readonly CompositeFormat Answer = CompositeFormat.Parse("Open settings, choose billing, then follow the steps for problem {0}.");
    }

    internal static class Embedder
    {
        internal const string ModelId = "made-up-embedder";
        internal const int Dimensions = 384;
        internal const float WordNoise = 0.15f;
    }

    internal static class Provider
    {
        internal const string Name = "made-up-provider";
        internal const string ModelId = "made-up-model";
        internal const string Endpoint = "https://provider.invalid/";
        internal const int MinDelayMilliseconds = 80;
        internal const int MaxDelayMilliseconds = 400;
        internal const int InputTokens = 24;
        internal const int OutputTokens = 60;
    }

    internal static class Routes
    {
        internal const string Root = "/";
        internal const string Dashboard = "/semdis";
    }
}
