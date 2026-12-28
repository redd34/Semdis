namespace Semdis.Extensions.AI.Observation;

/// <summary>What happened to admitting the provider response. An open set.</summary>
public enum ChatAdmissionResult
{
    /// <summary>Admission did not apply (bypass, hit, failure).</summary>
    NotApplicable = 0,

    /// <summary>A new entry was stored.</summary>
    Stored = 1,

    /// <summary>An existing entry was replaced.</summary>
    Replaced = 2,

    /// <summary>The admission policy, or the source policy of the cache, rejected the response.</summary>
    RejectedByPolicy = 3,

    /// <summary>The scope was invalidated while the provider ran.</summary>
    RejectedStaleScope = 4,

    /// <summary>The response is too large for the policy or the engine.</summary>
    RejectedTooLarge = 5,

    /// <summary>
    /// The request was a would-hit, so the fresh response was not stored. A semantic hit that was refused by a decision, and an exact hit that was too old
    /// or lost its sources, do not count as one.
    /// </summary>
    SkippedWouldHit = 6,

    /// <summary>The response was incomplete, or the probe did not finish.</summary>
    SkippedIncomplete = 7,

    /// <summary>The mode changed to bypass before admission.</summary>
    SkippedModeChanged = 8,

    /// <summary>Storing failed.</summary>
    Failed = 9,

    /// <summary>Storing overran its deadline.</summary>
    TimedOut = 10,
}
