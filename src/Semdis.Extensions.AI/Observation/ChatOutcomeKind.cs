namespace Semdis.Extensions.AI.Observation;

/// <summary>What the cache would have done with a request. An open set: later phases add kinds, so observers must tolerate unknown values.</summary>
public enum ChatOutcomeKind
{
    /// <summary>The request did not touch the cache.</summary>
    Bypassed = 0,

    /// <summary>The cache would have answered with an exact match.</summary>
    WouldHitExact = 1,

    /// <summary>The cache would have answered with a semantic match.</summary>
    WouldHitSemantic = 2,

    /// <summary>The cache would not have had an answer.</summary>
    WouldMiss = 3,

    /// <summary>A cache stage failed or timed out; the request proceeded without cache work.</summary>
    CacheUnavailable = 4,

    /// <summary>The cache answered with an exact match and the provider was not called (serve mode).</summary>
    ServedExact = 5,

    /// <summary>The cache answered with a semantic match and the provider was not called (serve mode).</summary>
    ServedSemantic = 6,

    /// <summary>The cache had a hit but the hit verifier rejected it, so the provider was called (serve mode).</summary>
    HitRejected = 7,
}
