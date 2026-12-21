using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Eval.Constants;

namespace Semdis.Eval;

/// <summary>
/// The two experiments. Both go through the public cache API (<see cref="ISemdisScopedCache.SetAsync"/> then
/// <see cref="ISemdisScopedCache.GetAsync"/>), so the scores are what the cache itself reports.
/// </summary>
public static class Experiments
{
    /// <summary>
    /// Experiment 1: for each pair, stores question 1 in a scope of its own, looks up question 2 and records the similarity.
    /// </summary>
    /// <param name="cache">A cache with a near-zero threshold, so every lookup reports the best match.</param>
    /// <param name="pairs">The labelled pairs.</param>
    /// <returns>The similarity for each pair, in order (0 for a miss).</returns>
    public static async Task<float[]> RunPairsAsync(ISemdisCache cache, IReadOnlyList<QuestionPair> pairs)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(pairs);
        float[] scores = new float[pairs.Count];
        for (int i = 0; i < pairs.Count; i++)
        {
            ISemdisScopedCache scope = cache.ForScope(Scope(EvalConstants.Scope.PairContextPrefix + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            QuestionPair pair = pairs[i];
            _ = await scope.SetAsync(pair.Question1, new CachedResponse(pair.Qid1)).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The cache rejected question {pair.Qid1}.");
            CacheLookupResult result = await scope.GetAsync(pair.Question2).ConfigureAwait(false);
            scores[i] = result.Similarity;
        }

        return scores;
    }

    /// <summary>
    /// Experiment 2: loads <paramref name="count"/> questions into one scope. Half come from duplicate pairs and are looked up
    /// with their held-out paraphrase; half come from non-duplicate pairs and are looked up with the related but different
    /// question. The same number of questions from groups with nothing loaded are looked up too.
    /// </summary>
    /// <param name="cache">A cache with a near-zero threshold.</param>
    /// <param name="allPairs">Every pair in the dataset, used to group duplicates and to pick questions.</param>
    /// <param name="count">How many questions to load.</param>
    /// <param name="random">The seeded random source.</param>
    /// <returns>One result per lookup.</returns>
    public static async Task<List<PopulatedLookup>> RunPopulatedAsync(ISemdisCache cache, IReadOnlyList<QuestionPair> allPairs, int count, Random random)
    {
        ArgumentNullException.ThrowIfNull(cache);
        ArgumentNullException.ThrowIfNull(allPairs);
        ArgumentNullException.ThrowIfNull(random);

        // Labels are pairwise, so A~B and B~C put A, B and C in one group. A hit is correct only inside the query's own group.
        // Each chosen pair uses up both of its groups, so no query has a second right (or second unlabelled) answer in the scope.
        var groups = new DuplicateGroups(allPairs);
        QuestionPair[] candidates = [.. allPairs.Where(p => !string.Equals(p.Question1.Trim(), p.Question2.Trim(), StringComparison.OrdinalIgnoreCase))];
        random.Shuffle(candidates);
        var usedGroups = new HashSet<string>(StringComparer.Ordinal);
        var chosen = new List<QuestionPair>();
        int paraphrases = 0;
        int related = 0;
        foreach (QuestionPair pair in candidates)
        {
            if (paraphrases + related == count)
            {
                break;
            }

            string group1 = groups.Find(pair.Qid1);
            string group2 = groups.Find(pair.Qid2);
            bool wanted = pair.IsDuplicate ? paraphrases < count / 2 : related < count - (count / 2);
            if (wanted && !usedGroups.Contains(group1) && !usedGroups.Contains(group2))
            {
                usedGroups.Add(group1);
                usedGroups.Add(group2);
                chosen.Add(pair);
                if (pair.IsDuplicate)
                {
                    paraphrases++;
                }
                else
                {
                    related++;
                }
            }
        }

        // Unrelated questions: from groups with nothing chosen (and not the same text as a loaded one), so any hit on them is wrong.
        var loadedTexts = new HashSet<string>(chosen.Select(p => p.Question1.Trim()), StringComparer.OrdinalIgnoreCase);
        (string Qid, string Text)[] unrelated = [.. allPairs
            .SelectMany(p => new[] { (p.Qid1, p.Question1), (p.Qid2, p.Question2) })
            .DistinctBy(q => q.Item1, StringComparer.Ordinal)
            .Where(q => !usedGroups.Contains(groups.Find(q.Item1)) && !loadedTexts.Contains(q.Item2.Trim()))];
        random.Shuffle(unrelated);

        ISemdisScopedCache scope = cache.ForScope(Scope(EvalConstants.Scope.PopulatedContext));
        foreach (QuestionPair pair in chosen)
        {
            _ = await scope.SetAsync(pair.Question1, new CachedResponse(pair.Qid1)).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The cache rejected question {pair.Qid1}.");
        }

        IEnumerable<(string Qid, string Text, LookupKind Kind)> queries = chosen
            .Select(p => (p.Qid2, p.Question2, p.IsDuplicate ? LookupKind.Paraphrase : LookupKind.Related))
            .Concat(unrelated.Take(chosen.Count / 2).Select(q => (q.Qid, q.Text, LookupKind.Unrelated)));
        var lookups = new List<PopulatedLookup>();
        foreach ((string qid, string text, LookupKind kind) in queries)
        {
            CacheLookupResult result = await scope.GetAsync(text).ConfigureAwait(false);
            bool correct = result.IsHit && string.Equals(groups.Find(result.Entry.Response.Text), groups.Find(qid), StringComparison.Ordinal);
            lookups.Add(new PopulatedLookup(result.Similarity, kind, correct));
        }

        return lookups;
    }

    private static SemdisScope Scope(string requestContext) => new()
    {
        TenantId = EvalConstants.Scope.TenantId,
        AuthorizationScope = EvalConstants.Scope.AuthorizationScope,
        KnowledgeRevision = EvalConstants.Scope.KnowledgeRevision,
        RequestContext = requestContext,
    };

    /// <summary>Union-find over question ids, joined by every duplicate label.</summary>
    private sealed class DuplicateGroups
    {
        private readonly Dictionary<string, string> _parent = new(StringComparer.Ordinal);

        public DuplicateGroups(IEnumerable<QuestionPair> pairs)
        {
            foreach (QuestionPair pair in pairs.Where(p => p.IsDuplicate))
            {
                string a = Find(pair.Qid1);
                string b = Find(pair.Qid2);
                if (!string.Equals(a, b, StringComparison.Ordinal))
                {
                    _parent[a] = b;
                }
            }
        }

        public string Find(string id)
        {
            while (_parent.TryGetValue(id, out string? parent) && !string.Equals(parent, id, StringComparison.Ordinal))
            {
                id = parent;
            }

            return id;
        }
    }
}
