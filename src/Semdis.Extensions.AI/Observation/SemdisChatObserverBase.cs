using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Observation;

/// <summary>
/// A template for outcome observers. <see cref="OnOutcome"/> routes each outcome by its kind to a protected hook that does nothing by default,
/// so a derived observer overrides only the kinds it cares about.
/// </summary>
public abstract class SemdisChatObserverBase : ISemdisChatObserver
{
    /// <inheritdoc/>
    public virtual void OnOutcome(in ChatCacheOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case ChatOutcomeKind.Bypassed:
                OnBypassed(in outcome);
                break;
            case ChatOutcomeKind.WouldHitExact:
            case ChatOutcomeKind.WouldHitSemantic:
                OnWouldHit(in outcome);
                break;
            case ChatOutcomeKind.WouldMiss:
                OnWouldMiss(in outcome);
                break;
            case ChatOutcomeKind.CacheUnavailable:
                OnCacheUnavailable(in outcome);
                break;
            case ChatOutcomeKind.ServedExact:
            case ChatOutcomeKind.ServedSemantic:
                OnServed(in outcome);
                break;
            case ChatOutcomeKind.HitRejected:
                OnHitRejected(in outcome);
                break;
            default:
                OnOther(in outcome);
                break;
        }
    }

    /// <summary>Called for a request that did not touch the cache.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnBypassed(in ChatCacheOutcome outcome)
    {
    }

    /// <summary>Called for a request the cache would have answered, exactly or semantically.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnWouldHit(in ChatCacheOutcome outcome)
    {
    }

    /// <summary>Called for a request the cache would not have had an answer for.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnWouldMiss(in ChatCacheOutcome outcome)
    {
    }

    /// <summary>Called when a cache stage failed or timed out and the request proceeded without cache work.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnCacheUnavailable(in ChatCacheOutcome outcome)
    {
    }

    /// <summary>Called when a cached answer was served and the provider was not called.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnServed(in ChatCacheOutcome outcome)
    {
    }

    /// <summary>Called when a hit was rejected by the hit verifier and the provider was called instead.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnHitRejected(in ChatCacheOutcome outcome)
    {
    }

    /// <summary>Called for any other kind. Later phases add kinds, so observers must tolerate unknown values.</summary>
    /// <param name="outcome">The outcome.</param>
    protected virtual void OnOther(in ChatCacheOutcome outcome)
    {
    }
}
