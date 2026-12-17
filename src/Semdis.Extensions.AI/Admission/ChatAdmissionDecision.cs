using Semdis.Extensions.AI.Constants;

namespace Semdis.Extensions.AI.Admission;

/// <summary>The admission policy's verdict.</summary>
/// <param name="Admit">Whether the response may be stored.</param>
/// <param name="Code">A short code that explains a rejection.</param>
public readonly record struct ChatAdmissionDecision(bool Admit, string Code)
{
    /// <summary>Gets the decision to admit.</summary>
    public static ChatAdmissionDecision Allow { get; } = new(true, ChatConstants.Codes.Admission.Allowed);

    /// <summary>Creates a rejection.</summary>
    /// <param name="code">A short code.</param>
    /// <returns>The decision.</returns>
    public static ChatAdmissionDecision Reject(string code) => new(false, code);
}
