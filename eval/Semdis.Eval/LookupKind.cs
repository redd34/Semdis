namespace Semdis.Eval;

/// <summary>What a lookup in the populated-cache experiment asks.</summary>
public enum LookupKind
{
    /// <summary>A held-out paraphrase of a loaded question: the right answer is that question.</summary>
    Paraphrase,

    /// <summary>A question labelled as different from a loaded question it was paired with: any hit is wrong.</summary>
    Related,

    /// <summary>A question from a group with nothing loaded: any hit is wrong.</summary>
    Unrelated,
}
