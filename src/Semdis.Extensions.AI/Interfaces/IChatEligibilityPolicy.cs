using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Decides whether a request may touch the cache at all.</summary>
public interface IChatEligibilityPolicy
{
    /// <summary>Evaluates a request.</summary>
    /// <param name="request">The request.</param>
    /// <param name="options">The options snapshot of this request.</param>
    /// <returns>A reason to bypass, or <see langword="null"/> when the request is eligible.</returns>
    BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options);
}
