namespace Semdis.Calibration;

/// <summary>Whether a calibration found a threshold.</summary>
public enum ThresholdCalibrationStatus
{
    /// <summary>There are fewer matches than <see cref="ThresholdCalibration.MatchesNeeded"/>, so no threshold could be shown to be safe.</summary>
    NotEnoughData = 0,

    /// <summary>There are at least <see cref="ThresholdCalibration.MatchesNeeded"/> matches, but no threshold could be shown to be safe: too many were wrong, or more matches are needed.</summary>
    NoSafeThreshold = 1,

    /// <summary>A threshold was found.</summary>
    Found = 2,
}
