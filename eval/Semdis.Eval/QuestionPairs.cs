using Semdis.Eval.Constants;

namespace Semdis.Eval;

/// <summary>Reads labelled pairs from a tab-separated file with a header row, such as the GLUE QQP <c>dev.tsv</c>.</summary>
public static class QuestionPairs
{
    /// <summary>
    /// Reads the pairs. The header must name <c>question1</c>, <c>question2</c> and <c>is_duplicate</c> (1 for a duplicate);
    /// <c>qid1</c> and <c>qid2</c> are optional. Rows with the wrong number of fields or an empty question are skipped.
    /// </summary>
    /// <param name="reader">The file.</param>
    /// <returns>The pairs in file order.</returns>
    public static List<QuestionPair> Read(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        string[] header = (reader.ReadLine() ?? string.Empty).Split('\t');
        int q1 = Column(header, EvalConstants.Dataset.Question1Column);
        int q2 = Column(header, EvalConstants.Dataset.Question2Column);
        int label = Column(header, EvalConstants.Dataset.LabelColumn);
        int id1 = Array.IndexOf(header, EvalConstants.Dataset.Qid1Column);
        int id2 = Array.IndexOf(header, EvalConstants.Dataset.Qid2Column);

        var pairs = new List<QuestionPair>();
        while (reader.ReadLine() is { } line)
        {
            string[] fields = line.Split('\t');
            if (fields.Length != header.Length || string.IsNullOrWhiteSpace(fields[q1]) || string.IsNullOrWhiteSpace(fields[q2]))
            {
                continue;
            }

            pairs.Add(new QuestionPair(
                id1 >= 0 ? fields[id1] : fields[q1],
                id2 >= 0 ? fields[id2] : fields[q2],
                fields[q1],
                fields[q2],
                string.Equals(fields[label].Trim(), EvalConstants.Dataset.DuplicateLabel, StringComparison.Ordinal)));
        }

        return pairs;
    }

    private static int Column(string[] header, string name)
    {
        int index = Array.IndexOf(header, name);
        return index >= 0 ? index : throw new InvalidDataException($"The pairs file has no '{name}' column.");
    }
}
