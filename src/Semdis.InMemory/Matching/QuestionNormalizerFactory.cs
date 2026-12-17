using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.InMemory.Interfaces;

namespace Semdis.InMemory.Matching;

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
