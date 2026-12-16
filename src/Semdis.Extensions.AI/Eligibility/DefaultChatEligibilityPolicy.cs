namespace Semdis;

/// <summary>The default policy: the built-in safety rules in a fixed order, then custom rules. The first reason wins, so custom rules can only add bypasses.</summary>
public sealed class DefaultChatEligibilityPolicy : IChatEligibilityPolicy
{
    private readonly IChatBypassRule[] _custom;
    private readonly IChatProviderAdapter[] _adapters;

    /// <summary>Initializes a new instance of the <see cref="DefaultChatEligibilityPolicy"/> class.</summary>
    /// <param name="customRules">Rules that run after the built-ins.</param>
    /// <param name="adapters">Trusted provider adapters that may relax the raw representation and unknown property rules.</param>
    public DefaultChatEligibilityPolicy(IEnumerable<IChatBypassRule>? customRules = null, IEnumerable<IChatProviderAdapter>? adapters = null)
    {
        _custom = customRules?.ToArray() ?? [];
        _adapters = adapters?.ToArray() ?? [];
    }

    /// <inheritdoc/>
    public BypassReason? Evaluate(ChatRequestView request, SemdisChatOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        foreach (BuiltInChatBypassRules.Rule rule in BuiltInChatBypassRules.Ordered)
        {
            if (rule(request, options, _adapters) is { } reason)
            {
                return reason;
            }
        }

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
