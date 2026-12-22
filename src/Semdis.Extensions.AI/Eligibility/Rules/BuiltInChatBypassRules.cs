using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Eligibility.Rules;

/// <summary>The built-in, safety-critical bypass rules in their fixed evaluation order (cheapest first). Custom rules run after these and can only add bypasses.</summary>
public class BuiltInChatBypassRules : IBuiltInChatBypassRules
{
    private readonly IChatOptionsPropertyCatalog _catalog;
    private readonly ChatBypassRuleCheck[] _ordered;

    /// <summary>Initializes a new instance of the <see cref="BuiltInChatBypassRules"/> class.</summary>
    /// <param name="catalog">The catalog of known chat option properties, or <see langword="null"/> for the shared default.</param>
    public BuiltInChatBypassRules(IChatOptionsPropertyCatalog? catalog = null)
    {
        _catalog = catalog ?? ChatOptionsProperties.Default;
        _ordered =
        [
            Streaming,
            Background,
            ConversationId,
            Tools,
            ToolMode,
            UnsupportedRole,
            MultiTurn,
            NonText,
            EmptyQuestion,
            QuestionTooLong,
            Temperature,
            UnsetTemperature,
            RawRepresentation,
            UnknownProperties,
            UnknownOptions,
        ];
    }

    /// <summary>Gets the shared instance.</summary>
    public static BuiltInChatBypassRules Default { get; } = new();

    /// <inheritdoc/>
    public IReadOnlyList<ChatBypassRuleCheck> Ordered => _ordered;

    private static BypassReason? Streaming(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        r.IsStreaming && !o.ObserveStreaming ? BypassReason.StreamingDisabled : null;

    private static BypassReason? Background(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a)
    {
        if (!o.Bypass.BackgroundResponses || r.Options is null)
        {
            return null;
        }

        if (r.Options.AllowBackgroundResponses == true)
        {
            return BypassReason.Background;
        }

        return r.Options.ContinuationToken is not null ? BypassReason.ContinuationToken : null;
    }

    private static BypassReason? ConversationId(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        o.Bypass.ConversationId && r.Options?.ConversationId is not null ? BypassReason.ConversationId : null;

    private static BypassReason? Tools(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        o.Bypass.Tools && r.Options is { } opts && (opts.Tools is { Count: > 0 } || opts.AllowMultipleToolCalls is not null) ? BypassReason.Tools : null;

    private static BypassReason? ToolMode(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        o.Bypass.Tools && r.Options?.ToolMode is not null and not NoneChatToolMode ? BypassReason.ToolMode : null;

    private static BypassReason? UnsupportedRole(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a)
    {
        foreach (ChatMessage? message in r.Messages)
        {
            if (message is null)
            {
                return BypassReason.UnsupportedRole;
            }

            ChatRole role = message.Role;
            if (!(ChatRequestView.IsSystemRole(role) || role == ChatRole.User || role == ChatRole.Assistant || role == ChatRole.Tool))
            {
                return BypassReason.UnsupportedRole;
            }
        }

        return null;
    }

    private static BypassReason? MultiTurn(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a)
    {
        if (!o.Bypass.MultiTurn)
        {
            return null;
        }

        int users = 0;
        foreach (ChatMessage message in r.Messages)
        {
            if (message.Role == ChatRole.User)
            {
                users++;
            }
            else if (message.Role == ChatRole.Assistant || message.Role == ChatRole.Tool)
            {
                return BypassReason.MultiTurn;
            }
        }

        return users == 1 ? null : BypassReason.MultiTurn;
    }

    private static BypassReason? NonText(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a)
    {
        if (!o.Bypass.NonTextContent)
        {
            return null;
        }

        foreach (ChatMessage message in r.Messages)
        {
            if (message.Contents is null)
            {
                continue;
            }

            foreach (AIContent content in message.Contents)
            {
                if (content is not TextContent)
                {
                    return BypassReason.NonText;
                }
            }
        }

        return null;
    }

    private static BypassReason? EmptyQuestion(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        string.IsNullOrWhiteSpace(r.Question) ? BypassReason.EmptyQuestion : null;

    private static BypassReason? QuestionTooLong(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        r.Question is { } q && q.Length > o.MaxQuestionChars ? BypassReason.QuestionTooLong : null;

    private static BypassReason? Temperature(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        o.Bypass.Temperature && r.Options?.Temperature is { } t && (t > o.MaxTemperature || float.IsNaN(t)) ? BypassReason.Temperature : null;

    private static BypassReason? UnsetTemperature(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> a) =>
        o.UnsetTemperature == UnsetTemperaturePolicy.Bypass && r.Options?.Temperature is null ? BypassReason.TemperatureUnset : null;

    private static BypassReason? RawRepresentation(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> adapters)
    {
        if (!o.Bypass.RawRepresentation)
        {
            return null;
        }

        if (r.Options?.RawRepresentationFactory is not null && !AdapterTrusts(r, adapters, static (adapter, view) => adapter.TrustsRawRepresentationFactory(view.Options!)))
        {
            return BypassReason.RawRepresentation;
        }

        // A provider may send a native message or content object instead of the portable one, so opaque native data is as unknown as an untrusted property.
        foreach (ChatMessage? message in r.Messages)
        {
            if (message is null)
            {
                continue;
            }

            if (message.RawRepresentation is { } raw && !AdapterTrusts(r, adapters, (adapter, _) => adapter.TrustsRawRepresentation(raw)))
            {
                return BypassReason.RawRepresentation;
            }

            if (message.Contents is null)
            {
                continue;
            }

            foreach (AIContent content in message.Contents)
            {
                if (content?.RawRepresentation is { } contentRaw && !AdapterTrusts(r, adapters, (adapter, _) => adapter.TrustsRawRepresentation(contentRaw)))
                {
                    return BypassReason.RawRepresentation;
                }
            }
        }

        return null;
    }

    private static bool AdapterTrusts(ChatRequestView r, IReadOnlyList<IChatProviderAdapter> adapters, Func<IChatProviderAdapter, ChatRequestView, bool> trusts)
    {
        foreach (IChatProviderAdapter adapter in adapters)
        {
            if (adapter.AppliesTo(r.ClientMetadata) && trusts(adapter, r))
            {
                return true;
            }
        }

        return false;
    }

    private BypassReason? UnknownProperties(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> adapters)
    {
        if (!o.Bypass.UnknownAdditionalProperties)
        {
            return null;
        }

        if (r.Options?.AdditionalProperties is { Count: > 0 } optionProperties && HasUntrusted(optionProperties.Keys, r, o, adapters))
        {
            return BypassReason.UnknownProperties;
        }

        foreach (ChatMessage message in r.Messages)
        {
            if (message.AdditionalProperties is { Count: > 0 } messageProperties && HasUntrusted(messageProperties.Keys, r, o, adapters))
            {
                return BypassReason.UnknownProperties;
            }

            if (message.Contents is null)
            {
                continue;
            }

            foreach (AIContent content in message.Contents)
            {
                if (content?.AdditionalProperties is { Count: > 0 } contentProperties && HasUntrusted(contentProperties.Keys, r, o, adapters))
                {
                    return BypassReason.UnknownProperties;
                }
            }
        }

        return null;
    }

    private BypassReason? UnknownOptions(ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> adapters)
    {
        // Forward safety: a ChatOptions property this version of Semdis does not know (a newer Microsoft.Extensions.AI, or a derived options type) may change the answer.
        if (r.Options is not { } options)
        {
            return null;
        }

        // Every refused name is collected, so the setup warning can name them all.
        List<string>? refused = null;
        foreach (System.Reflection.PropertyInfo property in _catalog.UnknownOf(options.GetType()))
        {
            object? value = property.GetValue(options);
            if (value is not null && !(property.PropertyType.IsValueType && value.Equals(Activator.CreateInstance(property.PropertyType))) && value is not System.Collections.ICollection { Count: 0 }
                && !AdapterTrusts(r, adapters, (adapter, view) => adapter.TrustsOptionsProperty(view.Options!, property.Name)))
            {
                (refused ??= []).Add(property.Name);
            }
        }

        if (refused is null)
        {
            return null;
        }

        r.RefusedOptions = refused;
        return BypassReason.UnknownOptions;
    }

    private bool HasUntrusted(IEnumerable<string> keys, ChatRequestView r, SemdisChatOptions o, IReadOnlyList<IChatProviderAdapter> adapters)
    {
        foreach (string key in keys)
        {
            if (!IsTrusted(key, r, o, adapters))
            {
                return true;
            }
        }

        return false;
    }

    /// <inheritdoc/>
    public bool IsTrusted(string key, ChatRequestView request, SemdisChatOptions options, IReadOnlyList<IChatProviderAdapter> adapters)
    {
        if (options.TrustedAdditionalProperties.Contains(key))
        {
            return true;
        }

        foreach (IChatProviderAdapter adapter in adapters)
        {
            if (adapter.AppliesTo(request.ClientMetadata) && adapter.TrustsAdditionalProperty(key))
            {
                return true;
            }
        }

        return false;
    }
}
