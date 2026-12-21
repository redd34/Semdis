using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Matching;

/// <summary>Chooses the default normalizer for an <see cref="ExactMatchMode"/>.</summary>
public class QuestionNormalizerFactory : IQuestionNormalizerFactory
{
    /// <inheritdoc/>
    public virtual IQuestionNormalizer Create(ExactMatchMode mode) => mode switch
    {
        ExactMatchMode.Ordinal => new OrdinalQuestionNormalizer(),
        ExactMatchMode.NormalizedIgnoreCase => new UnicodeQuestionNormalizer(ignoreCase: true),
        _ => new UnicodeQuestionNormalizer(ignoreCase: false),
    };
}
