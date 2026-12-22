using Semdis.Extensions.AI.Observation;

// The README's example observer. Compiled only against the patched source (run C).
sealed class PairLog : SemdisChatObserverBase
{
    protected override void OnWouldHit(in ChatCacheOutcome o) =>
        File.AppendAllText("pairs.tsv", $"{o.MatchedQuestion}\t{o.Question}\t{o.Similarity}\n");
}
