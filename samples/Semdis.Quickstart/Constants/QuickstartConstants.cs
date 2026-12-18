namespace Semdis.Quickstart.Constants;

/// <summary>Every string and number the quickstart uses, in one place.</summary>
internal static class QuickstartConstants
{
    internal static class Embedder
    {
        internal const string ModelId = "toy-bag-of-words";

        /// <summary>One dimension per concept, plus one spare dimension for text that has no known concept.</summary>
        internal const int Dimensions = 4;

        internal const int UnknownDimension = 3;
    }

    /// <summary>Words that share a meaning share a dimension, so reworded questions get similar vectors.</summary>
    internal static readonly IReadOnlyDictionary<string, int> s_wordDimensions = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["reset"] = 0,
        ["change"] = 0,
        ["forgot"] = 0,
        ["recover"] = 0,
        ["password"] = 1,
        ["passcode"] = 1,
        ["refund"] = 2,
        ["return"] = 2,
    };

    internal static class Scope
    {
        internal const string TenantId = "contoso";
        internal const string AuthorizationScope = "public";
        internal const string KnowledgeRevision = "kb-1";
        internal const string RequestContext = "quickstart:v1";
    }

    internal static class Demo
    {
        internal const float Threshold = 0.9f;
        internal const string Question = "How do I reset my password?";
        internal const string Reworded = "I forgot my password, how do I change it?";
        internal const string Answer = "Use the Forgot password link on the sign-in page.";
        internal const string ResultFormat = "{0} (similarity {1:F2}): {2}";
    }
}
