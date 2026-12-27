using System.ComponentModel.DataAnnotations;
using Semdis.Abstractions.Interfaces;

namespace Semdis.InMemory.Indexing;

/// <summary>Creates <see cref="HnswVectorIndex"/> instances, or a flat index when switched off.</summary>
public class HnswVectorIndexFactory : IVectorIndexFactory
{
    private readonly FlatVectorIndexFactory _flat = new();
    private readonly HnswIndexOptions _options;

    /// <summary>Initializes a new instance of the <see cref="HnswVectorIndexFactory"/> class.</summary>
    /// <param name="options">The settings. Values are copied; <see langword="null"/> means the defaults.</param>
    /// <exception cref="ArgumentException">A setting is invalid.</exception>
    public HnswVectorIndexFactory(HnswIndexOptions? options = null)
    {
        options ??= new HnswIndexOptions();
        IReadOnlyList<ValidationResult> problems = options.FindProblems();
        if (problems.Count > 0)
        {
            throw new ArgumentException(problems[0].ErrorMessage, nameof(options));
        }

        _options = new HnswIndexOptions
        {
            Enabled = options.Enabled,
            MinEntries = options.MinEntries,
            MaxLinks = options.MaxLinks,
            BuildCandidates = options.BuildCandidates,
            SearchCandidates = options.SearchCandidates,
        };
    }

    /// <inheritdoc/>
    public IVectorIndex Create(int dimensions) => _options.Enabled ? new HnswVectorIndex(dimensions, _options) : _flat.Create(dimensions);

    /// <inheritdoc/>
    public long EstimateBytesPerVector(int dimensions) => _options.Enabled ? new HnswLayout(_options.MaxLinks).BytesPerVector : 0;
}
