namespace Semdis.InMemory;

/// <summary>Chooses the default normalizer for an <see cref="ExactMatchMode"/>.</summary>
public static class QuestionNormalizerFactory
{
    /// <summary>Creates the normalizer for <paramref name="mode"/>.</summary>
    /// <param name="mode">The exact match mode.</param>
    /// <returns>A normalizer.</returns>
    public static IQuestionNormalizer Create(ExactMatchMode mode) => mode switch
    {
        ExactMatchMode.Ordinal => new OrdinalQuestionNormalizer(),
        ExactMatchMode.NormalizedIgnoreCase => new UnicodeQuestionNormalizer(ignoreCase: true),
        _ => new UnicodeQuestionNormalizer(ignoreCase: false),
    };
}
