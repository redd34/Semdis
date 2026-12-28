using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.Calibration;

/// <summary>
/// Tries the thresholds from low to high and returns the first that passes an exact binomial test. The allowed chance of a mistake is divided by
/// the number of thresholds (Bonferroni), because each one tried is one more chance to pass by luck.
/// </summary>
public class ThresholdCalibrator : IThresholdCalibrator
{
    /// <inheritdoc/>
    public virtual ThresholdCalibration Calibrate(IReadOnlyCollection<LabelledMatch> matches, float observedThreshold, double maxWrongRate, double confidence = SemdisConstants.Defaults.CalibrationConfidence)
    {
        Validate(matches, observedThreshold, maxWrongRate, confidence);

        List<float> thresholds = ThresholdsFrom(observedThreshold);
        double delta = (1 - confidence) / thresholds.Count;
        int needed = int.CreateSaturating(Math.Ceiling(Math.Log(delta) / double.LogP1(-maxWrongRate)));

        foreach (float threshold in thresholds)
        {
            (int hits, int wrong) = CountHits(matches, threshold);
            if (hits > 0 && BinomialCdf(hits, wrong, maxWrongRate) <= delta)
            {
                return new ThresholdCalibration
                {
                    Status = ThresholdCalibrationStatus.Found,
                    Threshold = threshold,
                    WrongRateUpperBound = WrongRateUpperBound(hits, wrong, delta),
                    Matches = matches.Count,
                    Hits = hits,
                    WrongHits = wrong,
                    HitsKept = (double)hits / matches.Count,
                    MatchesNeeded = needed,
                };
            }
        }

        return new ThresholdCalibration
        {
            Status = matches.Count < needed ? ThresholdCalibrationStatus.NotEnoughData : ThresholdCalibrationStatus.NoSafeThreshold,
            Matches = matches.Count,
            MatchesNeeded = needed,
        };
    }

    private static void Validate(IReadOnlyCollection<LabelledMatch> matches, float observedThreshold, double maxWrongRate, double confidence)
    {
        ArgumentNullException.ThrowIfNull(matches);

        // Written as "not inside the range" so that NaN is refused too.
        if (observedThreshold is not (> 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(observedThreshold), observedThreshold, SemdisConstants.Messages.ObservedThresholdOutOfRange);
        }

        if (maxWrongRate is not (> 0 and < 1))
        {
            throw new ArgumentOutOfRangeException(nameof(maxWrongRate), maxWrongRate, SemdisConstants.Messages.ShareOutOfRange);
        }

        if (confidence is not (> 0 and < 1))
        {
            throw new ArgumentOutOfRangeException(nameof(confidence), confidence, SemdisConstants.Messages.ShareOutOfRange);
        }

        if (matches.Any(match => !float.IsFinite(match.Similarity) || match.Similarity < observedThreshold))
        {
            throw new ArgumentException(SemdisConstants.Messages.MatchBelowObservedThreshold, nameof(matches));
        }
    }

    // The list must not depend on the matches: the correction holds only for thresholds that were fixed before looking at them.
    private static List<float> ThresholdsFrom(float observedThreshold)
    {
        List<float> thresholds = [observedThreshold];
        for (int step = 1; step < SemdisConstants.Calibration.StepsPerUnit; step++)
        {
            float threshold = step / (float)SemdisConstants.Calibration.StepsPerUnit;
            if (threshold > observedThreshold)
            {
                thresholds.Add(threshold);
            }
        }

        return thresholds;
    }

    private static (int Hits, int Wrong) CountHits(IReadOnlyCollection<LabelledMatch> matches, float threshold)
    {
        int hits = 0;
        int wrong = 0;
        foreach (LabelledMatch match in matches)
        {
            if (match.Similarity >= threshold)
            {
                hits++;
                wrong += match.IsRight ? 0 : 1;
            }
        }

        return (hits, wrong);
    }

    // The chance of at most `wrong` wrong hits among `hits`, when each is wrong with chance `rate`.
    // It adds up logarithms, because (1 - rate)^hits is too small for a double when there are many hits.
    private static double BinomialCdf(int hits, int wrong, double rate)
    {
        if (wrong >= hits)
        {
            return 1;
        }

        double logOdds = Math.Log(rate) - double.LogP1(-rate);
        double logTerm = hits * double.LogP1(-rate);
        double sum = Math.Exp(logTerm);
        for (int k = 0; k < wrong; k++)
        {
            logTerm += Math.Log((double)(hits - k) / (k + 1)) + logOdds;
            sum += Math.Exp(logTerm);
        }

        return Math.Min(sum, 1);
    }

    // The one-sided Clopper-Pearson bound: the rate at which so few wrong hits would have a chance of only `delta`.
    private static double WrongRateUpperBound(int hits, int wrong, double delta)
    {
        if (wrong == 0)
        {
            return 1 - Math.Pow(delta, 1.0 / hits);
        }

        double low = (double)wrong / hits;
        double high = 1;
        for (int step = 0; step < SemdisConstants.Calibration.BoundSteps; step++)
        {
            double middle = (low + high) / 2;
            if (BinomialCdf(hits, wrong, middle) > delta)
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return high;
    }
}
