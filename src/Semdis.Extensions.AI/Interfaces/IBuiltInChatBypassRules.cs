using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Eligibility.Rules;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The built-in, safety-critical bypass rules in their fixed evaluation order. Custom rules run after these and can only add bypasses.</summary>
public interface IBuiltInChatBypassRules
{
    /// <summary>Gets the rules in evaluation order, cheapest first.</summary>
    IReadOnlyList<ChatBypassRuleCheck> Ordered { get; }

    /// <summary>Determines whether an additional property key is trusted, by the options or by an adapter that applies to the client.</summary>
    /// <param name="key">The key.</param>
    /// <param name="request">The request.</param>
    /// <param name="options">The options snapshot of the request.</param>
    /// <param name="adapters">The trusted provider adapters.</param>
    /// <returns><see langword="true"/> when the key is trusted.</returns>
    bool IsTrusted(string key, ChatRequestView request, SemdisChatOptions options, IReadOnlyList<IChatProviderAdapter> adapters);
}
