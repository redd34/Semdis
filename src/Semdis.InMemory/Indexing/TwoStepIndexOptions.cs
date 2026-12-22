using System.ComponentModel.DataAnnotations;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>Configures the two-step vector index. Values are read once, when the cache is built.</summary>
public class TwoStepIndexOptions : IValidatableObject
{
    /// <summary>
    /// Gets or sets a value indicating whether the index is used. <see langword="false"/> returns to the flat scan, with the same answers
    /// and no compressed copies, so one server can be switched back through configuration. The default is <see langword="true"/>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Gets or sets the number of entries in a scope at which compressed copies start. At least 128; the default is 256. They are dropped again below half of it.</summary>
    public int MinEntries { get; set; } = InMemoryConstants.TwoStepIndex.DefaultMinEntries;

    /// <summary>
    /// Gets or sets the number of leading dimensions the first step compares: a positive multiple of 64, or <see langword="null"/> (the default)
    /// for about a third. A value that is not smaller than a scope's vectors is ignored for that scope.
    /// </summary>
    public int? SliceDimensions { get; set; }

    /// <inheritdoc/>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => FindProblems();

    /// <summary>Finds the invalid settings.</summary>
    /// <returns>One result per invalid setting.</returns>
    internal IReadOnlyList<ValidationResult> FindProblems()
    {
        var problems = new List<ValidationResult>();
        if (MinEntries < InMemoryConstants.TwoStepIndex.LowestMinEntries)
        {
            problems.Add(new ValidationResult(InMemoryConstants.Messages.TwoStepMinEntries, [nameof(MinEntries)]));
        }

        if (SliceDimensions is { } slice && (slice <= 0 || slice % InMemoryConstants.TwoStepIndex.CodeAlignment != 0))
        {
            problems.Add(new ValidationResult(InMemoryConstants.Messages.TwoStepSliceDimensions, [nameof(SliceDimensions)]));
        }

        return problems;
    }
}
