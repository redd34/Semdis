namespace Semdis.Benchmarks.Constants;

/// <summary>Every number and string the benchmarks use, in one place.</summary>
internal static class BenchmarkConstants
{
    internal static class Corpus
    {
        internal const int EntryCount = 10_000;
        internal const int Dimensions = 1536;
        internal const int Seed = 20_260_101;
        internal const float Threshold = 0.9f;
        internal const float NearSimilarity = 0.95f;
        internal const string QuestionPrefix = "How do I fix problem number ";
        internal const string QuestionSuffix = " in the billing portal?";
        internal const string MissQuestion = "A question that was never cached anywhere";
        internal const string ResponseText = "A cached answer.";
    }

    internal static class Scope
    {
        internal const string Tenant = "bench-tenant";
        internal const string Authorization = "public";
        internal const string Revision = "kb-1";
        internal const string RequestContext = "benchmark:v1";
        internal const string Model = "bench-embedding-model";
    }

    internal static class Probes
    {
        // Same words as entry 4242, written so that Normalized matching has work to do (extra spaces, a decomposed accent).
        internal const int ProbeIndex = 4242;
        internal const string QuestionNeedingNormalization = "  How do I fix   problem number 4242 in the billing portal?  ";
    }

    internal static class Metrics
    {
        internal const string CacheName = "benchmark";
    }

    internal static class Messages
    {
        internal const string UnexpectedResult = "The benchmark would time the wrong path.";
        internal const string Hit = "hit";
        internal const string Miss = "miss";
    }
}
