using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Interfaces;

/// <summary>Chooses the default question normalizer for an <see cref="ExactMatchMode"/>.</summary>
[Experimental(InMemoryConstants.Diagnostics.ExperimentalId)]
public interface IQuestionNormalizerFactory
{
    /// <summary>Creates the normalizer for <paramref name="mode"/>.</summary>
    /// <param name="mode">The exact match mode.</param>
    /// <returns>A normalizer.</returns>
    IQuestionNormalizer Create(ExactMatchMode mode);
}
