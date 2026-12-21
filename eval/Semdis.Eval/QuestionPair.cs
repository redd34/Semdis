namespace Semdis.Eval;

/// <summary>One labelled pair of questions.</summary>
/// <param name="Qid1">The first question's id (the question text when the file has no ids).</param>
/// <param name="Qid2">The second question's id.</param>
/// <param name="Question1">The first question.</param>
/// <param name="Question2">The second question.</param>
/// <param name="IsDuplicate">The label: the two ask the same thing.</param>
public sealed record QuestionPair(string Qid1, string Qid2, string Question1, string Question2, bool IsDuplicate);
