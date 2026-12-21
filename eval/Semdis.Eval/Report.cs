using System.Globalization;
using System.Text;
using Semdis.Eval.Constants;

namespace Semdis.Eval;

/// <summary>Turns recorded similarities into per-threshold tables: Markdown for reading, CSV for tools.</summary>
public static class Report
{
    private static readonly CultureInfo s_invariant = CultureInfo.InvariantCulture;

    /// <summary>Experiment 1 per threshold: recall on duplicates, false-hit rate on non-duplicates and precision of hits.</summary>
    /// <param name="pairs">The pairs.</param>
    /// <param name="scores">The similarity for each pair.</param>
    /// <returns>The Markdown table and the CSV.</returns>
    public static (string Markdown, string Csv) Pairs(IReadOnlyList<QuestionPair> pairs, IReadOnlyList<float> scores)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(scores);
        int duplicates = pairs.Count(p => p.IsDuplicate);
        int nonDuplicates = pairs.Count - duplicates;
        var md = new StringBuilder("| Threshold | Duplicates hit (recall) | Non-duplicates hit (false-hit rate) | Precision of hits |\n|---:|---:|---:|---:|\n");
        var csv = new StringBuilder(EvalConstants.Output.PairsHeader).Append('\n');
        foreach (float t in EvalConstants.s_thresholds)
        {
            int hits = 0;
            int falseHits = 0;
            for (int i = 0; i < pairs.Count; i++)
            {
                if (scores[i] >= t)
                {
                    if (pairs[i].IsDuplicate)
                    {
                        hits++;
                    }
                    else
                    {
                        falseHits++;
                    }
                }
            }

            double precision = Ratio(hits, hits + falseHits);
            md.Append(s_invariant, $"| {t:F2} | {hits} / {duplicates} ({Percent(Ratio(hits, duplicates))}) | {falseHits} / {nonDuplicates} ({Percent(Ratio(falseHits, nonDuplicates))}) | {Percent(precision)} |\n");
            csv.Append(s_invariant, $"{t:F2},{hits},{duplicates},{Ratio(hits, duplicates):F4},{falseHits},{nonDuplicates},{Ratio(falseHits, nonDuplicates):F4},{precision:F4}\n");
        }

        return (md.ToString(), csv.ToString());
    }

    /// <summary>The raw similarity of every pair in experiment 1, to apply other thresholds later.</summary>
    /// <param name="pairs">The pairs.</param>
    /// <param name="scores">The similarity for each pair.</param>
    /// <returns>The CSV.</returns>
    public static string PairScores(IReadOnlyList<QuestionPair> pairs, IReadOnlyList<float> scores)
    {
        ArgumentNullException.ThrowIfNull(pairs);
        ArgumentNullException.ThrowIfNull(scores);
        var csv = new StringBuilder(EvalConstants.Output.PairsScoresHeader).Append('\n');
        for (int i = 0; i < pairs.Count; i++)
        {
            csv.Append(s_invariant, $"{pairs[i].Qid1},{pairs[i].Qid2},{(pairs[i].IsDuplicate ? 1 : 0)},{scores[i]:F6}\n");
        }

        return csv.ToString();
    }

    /// <summary>
    /// Experiment 2 per threshold: correct hits, wrong hits and misses for paraphrases, wrong hits for related and unrelated
    /// questions, and the precision of all hits with the three kinds in equal numbers.
    /// </summary>
    /// <param name="lookups">The lookups.</param>
    /// <returns>The Markdown table and the CSV.</returns>
    public static (string Markdown, string Csv) Populated(IReadOnlyList<PopulatedLookup> lookups)
    {
        ArgumentNullException.ThrowIfNull(lookups);
        int paraphrases = lookups.Count(l => l.Kind == LookupKind.Paraphrase);
        int related = lookups.Count(l => l.Kind == LookupKind.Related);
        int unrelated = lookups.Count(l => l.Kind == LookupKind.Unrelated);
        var md = new StringBuilder("| Threshold | Paraphrase: correct hit | Paraphrase: wrong hit | Paraphrase: miss | Related: wrong hit | Unrelated: wrong hit | Precision of hits |\n|---:|---:|---:|---:|---:|---:|---:|\n");
        var csv = new StringBuilder(EvalConstants.Output.PopulatedHeader).Append('\n');
        foreach (float t in EvalConstants.s_thresholds)
        {
            int correct = lookups.Count(l => l.Similarity >= t && l.IsCorrect);
            int paraphraseWrong = Wrong(LookupKind.Paraphrase);
            int miss = paraphrases - lookups.Count(l => l.Kind == LookupKind.Paraphrase && l.Similarity >= t);
            int relatedWrong = Wrong(LookupKind.Related);
            int unrelatedWrong = Wrong(LookupKind.Unrelated);
            double precision = Ratio(correct, lookups.Count(l => l.Similarity >= t));
            md.Append(s_invariant, $"| {t:F2} | {Percent(Ratio(correct, paraphrases))} | {Percent(Ratio(paraphraseWrong, paraphrases))} | {Percent(Ratio(miss, paraphrases))} | {Percent(Ratio(relatedWrong, related))} | {Percent(Ratio(unrelatedWrong, unrelated))} | {Percent(precision)} |\n");
            csv.Append(s_invariant, $"{t:F2},{correct},{paraphraseWrong},{miss},{paraphrases},{relatedWrong},{related},{unrelatedWrong},{unrelated},{precision:F4}\n");

            int Wrong(LookupKind kind) => lookups.Count(l => l.Kind == kind && l.Similarity >= t && !l.IsCorrect);
        }

        return (md.ToString(), csv.ToString());
    }

    private static double Ratio(int part, int whole) => whole == 0 ? 0 : (double)part / whole;

    private static string Percent(double ratio) => (ratio * 100).ToString("F1", s_invariant) + "%";
}
