namespace Semdis.Calibration;

/// <summary>The result of a calibration.</summary>
public sealed record ThresholdCalibration
{
    /// <summary>Gets whether a threshold was found.</summary>
    public required ThresholdCalibrationStatus Status { get; init; }

    /// <summary>Gets the lowest safe threshold, or <see langword="null"/> when none was found. A similarity equal to it is a hit.</summary>
    public float? Threshold { get; init; }

    /// <summary>Gets the highest wrong rate that the matches still allow at <see cref="Threshold"/>, or <see langword="null"/> when none was found.</summary>
    public double? WrongRateUpperBound { get; init; }

    /// <summary>Gets the number of matches given.</summary>
    public required int Matches { get; init; }

    /// <summary>Gets the number of matches at or above <see cref="Threshold"/>, or 0 when none was found.</summary>
    public int Hits { get; init; }

    /// <summary>Gets how many of <see cref="Hits"/> were wrong.</summary>
    public int WrongHits { get; init; }

    /// <summary>Gets the share of the matches that are still hits at <see cref="Threshold"/>, from 0 to 1.</summary>
    public double HitsKept { get; init; }

    /// <summary>Gets the fewest hits that can show a threshold to be safe, when none of them is wrong. With wrong ones it takes more.</summary>
    public required int MatchesNeeded { get; init; }
}
