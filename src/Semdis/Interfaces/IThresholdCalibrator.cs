using Semdis.Calibration;
using Semdis.Constants;

namespace Semdis.Interfaces;

/// <summary>Finds the lowest similarity threshold at which hits by meaning are rarely wrong, from matches that somebody has checked by hand.</summary>
public interface IThresholdCalibrator
{
    /// <summary>
    /// Finds the lowest threshold at which the wrong rate is at most <paramref name="maxWrongRate"/>. The wrong rate is the number of wrong hits
    /// divided by the number of all hits at or above the threshold. Exact hits are not part of it.
    /// </summary>
    /// <remarks>
    /// If the matches are a random sample of the would-be hits and independent of each other, the chance that the returned threshold has a true
    /// wrong rate above <paramref name="maxWrongRate"/> is at most 1 minus <paramref name="confidence"/>. The method cannot see that a sample is
    /// not random or that a label is wrong.
    /// </remarks>
    /// <param name="matches">The checked matches: all of a random sample, not only the ones that look doubtful. Keep repeats, because each one is a hit too.</param>
    /// <param name="observedThreshold">The threshold of the cache while the matches were collected. Nothing below it was seen, so no lower threshold is returned.</param>
    /// <param name="maxWrongRate">The highest wrong rate to accept, between 0 and 1. For example, 0.02 accepts 2 wrong hits in 100.</param>
    /// <param name="confidence">How sure the result must be, between 0 and 1.</param>
    /// <returns>The threshold, or the reason why there is none.</returns>
    /// <exception cref="ArgumentException">A number is out of range, or a match has a similarity below <paramref name="observedThreshold"/>.</exception>
    ThresholdCalibration Calibrate(IReadOnlyCollection<LabelledMatch> matches, float observedThreshold, double maxWrongRate, double confidence = SemdisConstants.Defaults.CalibrationConfidence);
}
