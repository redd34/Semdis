namespace Semdis.InMemory.Tests;

/// <summary>
/// Deterministic scopes, questions and synthetic 8-dimensional embeddings for a return-policy FAQ.
/// </summary>
internal static class TestData
{
    public const int Dimensions = 8;
    public const string Model = "test-embedding-8d";
    public const float Threshold = 0.9f;

    public const string ReturnQuestion = "How do I return an item?";
    public const string ReturnParaphrase = "Can I send my purchase back?";
    public const string UnrelatedQuestion = "What time does the store open on Sundays?";

    public static CachedResponse ReturnAnswer => new("Start a return from the Orders page within 30 days.");

    // Axis meaning (synthetic): 0 returns, 1 purchase, 2 refund, 3 opening hours, 4 location,
    // 5 weekend, 6 orders, 7 policy.
    public static float[] ReturnVector => [0.82f, 0.41f, 0.12f, 0.05f, 0.00f, 0.03f, 0.31f, 0.18f];

    public static float[] ReturnParaphraseVector => [0.79f, 0.45f, 0.10f, 0.08f, 0.02f, 0.00f, 0.33f, 0.15f];

    public static float[] UnrelatedVector => [0.02f, 0.07f, 0.03f, 0.88f, 0.41f, 0.22f, 0.01f, 0.09f];

    public static CacheScope Scope(
        string tenant = "contoso",
        string authorization = "role:customer",
        string revision = "kb-2026-12-01",
        string context = "faq-assistant:v1",
        string model = Model,
        int dimensions = Dimensions) => new()
        {
            TenantId = tenant,
            AuthorizationScope = authorization,
            KnowledgeRevision = revision,
            RequestContext = context,
            EmbeddingModel = model,
            EmbeddingDimensions = dimensions,
        };

    public static InMemoryStore Cache(float threshold = Threshold, ExactMatchMode exactMatch = ExactMatchMode.Normalized, InMemoryStoreComponents? components = null) =>
        new(new InMemoryStoreOptions { SimilarityThreshold = threshold, ExactMatch = exactMatch }, components ?? new InMemoryStoreComponents());

    /// <summary>
    /// Returns a unit vector whose cosine similarity with <see cref="Axis"/> is <paramref name="cosine"/>.
    /// </summary>
    public static float[] AtCosine(float cosine)
    {
        float[] vector = new float[Dimensions];
        vector[0] = cosine;
        vector[1] = MathF.Sqrt(1f - (cosine * cosine));
        return vector;
    }

    /// <summary>The first basis vector, used as the query for <see cref="AtCosine"/> candidates.</summary>
    public static float[] Axis => AtCosine(1f);

    public static CachedResponse Answer(string text) => new(text);
}
