using Semdis.Calibration;

namespace Semdis.Tests;

/// <summary>The calibrator gives the known values of the exact binomial test, and never a threshold that the labels do not support.</summary>
public sealed class ThresholdCalibratorTests
{
    private static readonly ThresholdCalibrator s_calibrator = new();

    private static IEnumerable<LabelledMatch> Labels(int count, float similarity, bool isRight) => Enumerable.Repeat(new LabelledMatch(similarity, isRight), count);

    [Fact]
    public void The_Lowest_Threshold_Is_Found_With_Just_Enough_Right_Matches()
    {
        ThresholdCalibration result = s_calibrator.Calibrate([.. Labels(597, 0.80f, isRight: true)], observedThreshold: 0.80f, maxWrongRate: 0.01);

        Assert.Equal(ThresholdCalibrationStatus.Found, result.Status);
        Assert.Equal(0.80f, result.Threshold);
        Assert.InRange(result.WrongRateUpperBound!.Value, 0.0099, 0.01);
        Assert.Equal(1, result.HitsKept);
    }

    [Fact]
    public void One_Match_Too_Few_Is_Not_Enough_Data()
    {
        ThresholdCalibration result = s_calibrator.Calibrate([.. Labels(596, 0.99f, isRight: true)], observedThreshold: 0.80f, maxWrongRate: 0.01);

        Assert.Equal(new ThresholdCalibration { Status = ThresholdCalibrationStatus.NotEnoughData, Matches = 596, MatchesNeeded = 597 }, result);
    }

    [Theory]
    [InlineData(500, 1)]
    [InlineData(1000, 8)]
    [InlineData(2000, 23)]
    public void A_Known_Number_Of_Wrong_Matches_Is_Allowed_And_One_More_Is_Not(int matches, int allowed)
    {
        ThresholdCalibrationStatus StatusWith(int wrong) =>
            s_calibrator.Calibrate([.. Labels(wrong, 0.995f, isRight: false), .. Labels(matches - wrong, 0.995f, isRight: true)], observedThreshold: 0.80f, maxWrongRate: 0.02).Status;

        Assert.Equal(ThresholdCalibrationStatus.Found, StatusWith(allowed));
        Assert.Equal(ThresholdCalibrationStatus.NoSafeThreshold, StatusWith(allowed + 1));
    }

    [Fact]
    public void Wrong_Matches_Near_The_Observed_Threshold_Raise_The_Result_Just_Above_Them()
    {
        LabelledMatch[] matches = [.. Labels(100, 0.805f, isRight: false), .. Labels(100, 0.805f, isRight: true), .. Labels(1, 0.95f, isRight: false), .. Labels(799, 0.95f, isRight: true)];

        ThresholdCalibration result = s_calibrator.Calibrate(matches, observedThreshold: 0.80f, maxWrongRate: 0.02);

        Assert.Equal(ThresholdCalibrationStatus.Found, result.Status);
        Assert.Equal(0.81f, result.Threshold);
        Assert.Equal(1000, result.Matches);
        Assert.Equal(800, result.Hits);
        Assert.Equal(1, result.WrongHits);
        Assert.Equal(0.8, result.HitsKept);
    }

    [Fact]
    public void Wrong_Matches_At_Every_Similarity_Leave_No_Safe_Threshold()
    {
        LabelledMatch[] matches = [.. Enumerable.Range(0, 3000).Select(i => new LabelledMatch(0.80f + (i % 20 * 0.01f), i % 3 != 0))];

        ThresholdCalibration result = s_calibrator.Calibrate(matches, observedThreshold: 0.80f, maxWrongRate: 0.05);

        Assert.Equal(ThresholdCalibrationStatus.NoSafeThreshold, result.Status);
        Assert.Null(result.Threshold);
        Assert.Null(result.WrongRateUpperBound);
    }

    // With 0.99 there is only one threshold to try, so the confidence is not divided and the published Clopper-Pearson values apply.
    [Theory]
    [InlineData(10, 1, 0.95, 0.394)]
    [InlineData(100, 5, 0.975, 0.113)]
    public void The_Bound_Matches_Known_Values(int matches, int wrong, double confidence, double expected)
    {
        ThresholdCalibration result = s_calibrator.Calibrate([.. Labels(wrong, 0.99f, isRight: false), .. Labels(matches - wrong, 0.99f, isRight: true)], observedThreshold: 0.99f, maxWrongRate: 0.5, confidence);

        Assert.Equal(expected, result.WrongRateUpperBound!.Value, precision: 3);
    }

    [Theory]
    [InlineData(0.79f)]
    [InlineData(float.NaN)]
    public void A_Match_That_The_Cache_Could_Not_Have_Observed_Is_Refused(float similarity)
        => Assert.Throws<ArgumentException>("matches", () => s_calibrator.Calibrate([new LabelledMatch(similarity, IsRight: true)], observedThreshold: 0.80f, maxWrongRate: 0.02));
}
