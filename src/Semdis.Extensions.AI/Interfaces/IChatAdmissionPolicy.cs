using Semdis.Extensions.AI.Admission;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Decides whether a completed miss may be stored.</summary>
public interface IChatAdmissionPolicy
{
    /// <summary>Evaluates a candidate.</summary>
    /// <param name="candidate">The candidate.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <returns>The decision.</returns>
    ChatAdmissionDecision Evaluate(ChatAdmissionCandidate candidate, SemdisChatOptions options);
}
