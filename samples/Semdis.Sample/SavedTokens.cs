using Semdis.Extensions.AI.Observation;

namespace Semdis.Sample;

/// <summary>Adds up the tokens that answers from the cache saved. Each one saves what it cost when the model wrote it.</summary>
public class SavedTokens : SemdisChatObserverBase
{
    private long _total;

    /// <summary>Gets the tokens saved so far, input and output together.</summary>
    public long Total => Interlocked.Read(ref _total);

    /// <inheritdoc/>
    protected override void OnServed(in ChatCacheOutcome outcome) =>
        Interlocked.Add(ref _total, (outcome.MatchedUsage?.InputTokens ?? 0) + (outcome.MatchedUsage?.OutputTokens ?? 0));
}
