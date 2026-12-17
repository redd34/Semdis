using Semdis.Extensions.AI.Eligibility.Rules;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Eligibility;

/// <summary>The default policy: the built-in safety rules in a fixed order, then custom rules. The first reason wins, so custom rules can only add bypasses.</summary>
public class DefaultChatEligibilityPolicy : ChatEligibilityPolicyBase
{
    private readonly IChatBypassRule[] _custom;
    private readonly IChatProviderAdapter[] _adapters;
    private readonly IBuiltInChatBypassRules _builtIn;

    /// <summary>Initializes a new instance of the <see cref="DefaultChatEligibilityPolicy"/> class.</summary>
    /// <param name="customRules">Rules that run after the built-ins.</param>
    /// <param name="adapters">Trusted provider adapters that may relax the raw representation and unknown property rules.</param>
    /// <param name="builtInRules">The built-in rules, or <see langword="null"/> for the shared default.</param>
    public DefaultChatEligibilityPolicy(IEnumerable<IChatBypassRule>? customRules = null, IEnumerable<IChatProviderAdapter>? adapters = null, IBuiltInChatBypassRules? builtInRules = null)
    {
        _custom = customRules?.ToArray() ?? [];
        _adapters = adapters?.ToArray() ?? [];
        _builtIn = builtInRules ?? BuiltInChatBypassRules.Default;
    }

    /// <inheritdoc/>
    protected override BypassReason? EvaluateBuiltInRules(ChatRequestView request, SemdisChatOptions options)
    {
        IReadOnlyList<ChatBypassRuleCheck> rules = _builtIn.Ordered;
        for (int i = 0; i < rules.Count; i++)
        {
            if (rules[i](request, options, _adapters) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }

    /// <inheritdoc/>
    protected override BypassReason? EvaluateCustomRules(ChatRequestView request, SemdisChatOptions options)
    {
        foreach (IChatBypassRule custom in _custom)
        {
            if (custom.Evaluate(request, options) is { } reason)
            {
                return reason;
            }
        }

        return null;
    }
}
