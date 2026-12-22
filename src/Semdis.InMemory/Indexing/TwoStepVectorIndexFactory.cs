using System.ComponentModel.DataAnnotations;
using Semdis.Abstractions.Interfaces;

namespace Semdis.InMemory.Indexing;

/// <summary>
/// Creates <see cref="TwoStepVectorIndex"/> instances, or a flat index where two steps cannot help: when switched off, for vectors under
/// 192 or over about 25,000 dimensions, and on processors without fast byte instructions. The answers are the same either way.
/// </summary>
public class TwoStepVectorIndexFactory : IVectorIndexFactory
{
    private readonly FlatVectorIndexFactory _flat = new();
    private readonly bool _enabled;
    private readonly int _minEntries;
    private readonly int? _sliceDimensions;

    /// <summary>Initializes a new instance of the <see cref="TwoStepVectorIndexFactory"/> class.</summary>
    /// <param name="options">The settings. Values are copied; <see langword="null"/> means the defaults.</param>
    /// <exception cref="ArgumentException">A setting is invalid.</exception>
    public TwoStepVectorIndexFactory(TwoStepIndexOptions? options = null)
    {
        options ??= new TwoStepIndexOptions();
        IReadOnlyList<ValidationResult> problems = options.FindProblems();
        if (problems.Count > 0)
        {
            throw new ArgumentException(problems[0].ErrorMessage, nameof(options));
        }

        _enabled = options.Enabled && IsHardwareSupported;
        _minEntries = options.MinEntries;
        _sliceDimensions = options.SliceDimensions;
    }

    /// <summary>Gets a value indicating whether this processor has the instructions the index needs. Without them every scope uses the flat scan.</summary>
    public static bool IsHardwareSupported => SignedByteDotProduct.IsAccelerated;

    /// <inheritdoc/>
    public IVectorIndex Create(int dimensions) =>
        TryGetLayout(dimensions, out TwoStepLayout layout) ? new TwoStepVectorIndex(layout, _minEntries) : _flat.Create(dimensions);

    /// <inheritdoc/>
    public long EstimateBytesPerVector(int dimensions) => TryGetLayout(dimensions, out TwoStepLayout layout) ? layout.BytesPerVector : 0;

    private bool TryGetLayout(int dimensions, out TwoStepLayout layout)
    {
        layout = default;
        return _enabled && TwoStepLayout.TryCreate(dimensions, _sliceDimensions, out layout);
    }
}
