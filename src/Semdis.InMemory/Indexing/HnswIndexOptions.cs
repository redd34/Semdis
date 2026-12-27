using System.ComponentModel.DataAnnotations;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Indexing;

/// <summary>Configures the HNSW vector index. Values are read once, when the cache is built.</summary>
public class HnswIndexOptions : IValidatableObject
{
    /// <summary>
    /// Gets or sets a value indicating whether the index is used. <see langword="false"/> returns to the flat scan, which is exact and keeps
    /// no graph, so one server can be switched back through configuration. The default is <see langword="true"/>.
    /// </summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Gets or sets the number of entries in a scope at which its graph starts. Smaller scopes are scanned and stay exact.
    /// At least 128; the default is 10,000. The graph is dropped again below half of it.
    /// </summary>
    public int MinEntries { get; set; } = InMemoryConstants.HnswIndex.DefaultMinEntries;

    /// <summary>
    /// Gets or sets the number of links a new entry gets on each level (M in the literature): 8 to 32, by default 16. An entry can hold twice as
    /// many on the lowest level. More links find more matches and cost memory and time for each write.
    /// </summary>
    public int MaxLinks { get; set; } = InMemoryConstants.HnswIndex.DefaultMaxLinks;

    /// <summary>
    /// Gets or sets how many near entries a write collects before it chooses the links (efConstruction in the literature):
    /// <see cref="MaxLinks"/> to 1,000, by default 100. A higher value gives a better graph and slower writes.
    /// </summary>
    public int BuildCandidates { get; set; } = InMemoryConstants.HnswIndex.DefaultBuildCandidates;

    /// <summary>
    /// Gets or sets how many live entries a lookup collects before it returns the best one (efSearch in the literature): 1 to 1,000, by default 64.
    /// A higher value misses fewer matches and makes lookups slower.
    /// </summary>
    public int SearchCandidates { get; set; } = InMemoryConstants.HnswIndex.DefaultSearchCandidates;

    /// <inheritdoc/>
    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext) => FindProblems();

    /// <summary>Finds the invalid settings.</summary>
    /// <returns>One result per invalid setting.</returns>
    internal IReadOnlyList<ValidationResult> FindProblems()
    {
        var problems = new List<ValidationResult>();
        if (MinEntries < InMemoryConstants.HnswIndex.LowestMinEntries)
        {
            problems.Add(new ValidationResult(InMemoryConstants.Messages.HnswMinEntries, [nameof(MinEntries)]));
        }

        if (MaxLinks is < InMemoryConstants.HnswIndex.LowestMaxLinks or > InMemoryConstants.HnswIndex.HighestMaxLinks)
        {
            problems.Add(new ValidationResult(InMemoryConstants.Messages.HnswMaxLinks, [nameof(MaxLinks)]));
        }

        if (BuildCandidates < MaxLinks || BuildCandidates > InMemoryConstants.HnswIndex.HighestCandidates)
        {
            problems.Add(new ValidationResult(InMemoryConstants.Messages.HnswBuildCandidates, [nameof(BuildCandidates)]));
        }

        if (SearchCandidates is < 1 or > InMemoryConstants.HnswIndex.HighestCandidates)
        {
            problems.Add(new ValidationResult(InMemoryConstants.Messages.HnswSearchCandidates, [nameof(SearchCandidates)]));
        }

        return problems;
    }
}
