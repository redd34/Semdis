using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Semdis.Abstractions.Embeddings;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Eligibility;
using Semdis.Extensions.AI.Eligibility.Rules;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Fingerprinting;

/// <summary>
/// The default fingerprinter: <c>chatctx-v2:</c> plus the SHA-256 of a binary canonical form of everything that can change the answer.
/// </summary>
/// <remarks>
/// The question, tenant, authorization, knowledge revision and embedding identity are deliberately not hashed: the question is the cache key, the other three are separate
/// scope fields (so they can be invalidated per scope), and the embedding identity is already folded into the cache scope. JSON schemas are canonicalised
/// (sorted keys, no whitespace) but this is not RFC 8785; formatting differences only cause a false miss, never a false hit.
/// </remarks>
public class Sha256ChatRequestFingerprinter : ChatRequestFingerprinterBase
{
    private static readonly byte[] s_domain = Encoding.ASCII.GetBytes(ChatConstants.Fingerprint.DomainText);

    // What a later Microsoft.Extensions.AI may add to the type.
    private static readonly PropertyInfo[] s_newReasoningProperties =
        [.. typeof(ReasoningOptions).GetProperties().Where(p => p.Name is not (nameof(ReasoningOptions.Effort) or nameof(ReasoningOptions.Output)))];

    private readonly IFingerprintContributor[] _contributors;
    private readonly IChatProviderAdapter[] _adapters;
    private readonly IBuiltInChatBypassRules _builtIn;

    /// <summary>Initializes a new instance of the <see cref="Sha256ChatRequestFingerprinter"/> class.</summary>
    /// <param name="contributors">Extra contributors, including provider adapters. Applied in ordinal name order.</param>
    /// <param name="builtInRules">The built-in rules that decide which additional properties are trusted, or <see langword="null"/> for the shared default.</param>
    public Sha256ChatRequestFingerprinter(IEnumerable<IFingerprintContributor>? contributors = null, IBuiltInChatBypassRules? builtInRules = null)
    {
        _builtIn = builtInRules ?? BuiltInChatBypassRules.Default;
        _contributors = (contributors ?? []).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
        _adapters = _contributors.OfType<IChatProviderAdapter>().ToArray();
        string? duplicate = _contributors.GroupBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new ArgumentException($"Two fingerprint contributors are named '{duplicate}'.", nameof(contributors));
        }
    }

    /// <inheritdoc/>
    public override int Version => ChatConstants.Fingerprint.Version;

    /// <inheritdoc/>
    protected override string HashPrefix => ChatConstants.Fingerprint.Prefix;

    /// <inheritdoc/>
    protected override void WriteRequest(ICanonicalWriter writer, ChatRequestView request, EmbedderIdentity embedder)
    {
        writer.WriteRaw(s_domain);
        SemdisChatOptions settings = request.Settings;
        ChatOptions? options = request.Options;
        ChatClientMetadata? metadata = request.ClientMetadata;

        writer.WriteInt64(ChatConstants.Fingerprint.Tags.VersionTag, ChatConstants.Fingerprint.Version);
        writer.WriteString(ChatConstants.Fingerprint.Tags.Provider, settings.ProviderIdentityOverride ?? metadata?.ProviderName);
        writer.WriteString(ChatConstants.Fingerprint.Tags.EndpointTag, NormalizeEndpoint(metadata?.ProviderUri));
        writer.WriteString(ChatConstants.Fingerprint.Tags.Model, request.ModelId);
        writer.WriteString(ChatConstants.Fingerprint.Tags.Instructions, options?.Instructions);
        WriteSystem(writer, request);
        writer.WriteString(ChatConstants.Fingerprint.Tags.UserAuthor, request.QuestionMessageIndex >= 0 ? request.Messages[request.QuestionMessageIndex].AuthorName : null);
        WriteFormat(writer, options?.ResponseFormat);
        writer.WriteDouble(ChatConstants.Fingerprint.Tags.Temperature, options?.Temperature);
        writer.WriteDouble(ChatConstants.Fingerprint.Tags.TopP, options?.TopP);
        writer.WriteInt64(ChatConstants.Fingerprint.Tags.TopK, options?.TopK);
        writer.WriteInt64(ChatConstants.Fingerprint.Tags.MaxOutputTokens, options?.MaxOutputTokens);
        writer.WriteDouble(ChatConstants.Fingerprint.Tags.FrequencyPenalty, options?.FrequencyPenalty);
        writer.WriteDouble(ChatConstants.Fingerprint.Tags.PresencePenalty, options?.PresencePenalty);
        writer.WriteInt64(ChatConstants.Fingerprint.Tags.Seed, options?.Seed);
        writer.WriteStringList(ChatConstants.Fingerprint.Tags.Stop, options?.StopSequences is { } stop ? stop.OrderBy(s => s, StringComparer.Ordinal).ToArray() : null);
        WriteTools(writer, options);
        WriteConversationState(writer, request);
        WriteReasoning(writer, options?.Reasoning);
        writer.WriteString(ChatConstants.Fingerprint.Tags.Salt, settings.FingerprintSalt);
        WriteHistory(writer, request);
        WriteTrusted(writer, request);
    }

    /// <inheritdoc/>
    protected override void WriteContributors(ICanonicalWriter writer, ChatRequestView request)
    {
        ChatClientMetadata? metadata = request.ClientMetadata;
        foreach (IFingerprintContributor contributor in _contributors)
        {
            if (contributor is IChatProviderAdapter adapter && !adapter.AppliesTo(metadata))
            {
                continue;
            }

            writer.WriteString(ChatConstants.Fingerprint.Tags.Contributor, contributor.Name);
            contributor.Contribute(request, writer.ForContributor(contributor.Name));
        }
    }

    private static string? NormalizeEndpoint(Uri? uri)
    {
        if (uri is null)
        {
            return null;
        }

        if (uri.IsAbsoluteUri)
        {
            return $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}:{uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}{uri.AbsolutePath}";
        }

        string original = uri.OriginalString;
        int cut = original.AsSpan().IndexOfAny(ChatConstants.Fingerprint.Endpoint.QueryDelimiter, ChatConstants.Fingerprint.Endpoint.FragmentDelimiter);
        return cut < 0 ? original : original[..cut];
    }

    private static void WriteSystem(ICanonicalWriter w, ChatRequestView request)
    {
        int count = 0;
        bool seenOther = false;
        bool leading = true;
        foreach (ChatMessage message in request.Messages)
        {
            if (ChatRequestView.IsSystemRole(message.Role))
            {
                count++;
                leading &= !seenOther;
            }
            else
            {
                seenOther = true;
            }
        }

        w.WriteInt64(ChatConstants.Fingerprint.Tags.System, count);
        for (int i = 0; i < request.Messages.Count; i++)
        {
            ChatMessage message = request.Messages[i];
            if (!ChatRequestView.IsSystemRole(message.Role))
            {
                continue;
            }

            // Where a system message sits can change the answer ([system, user] is not [user, system]). Written only when a system message comes
            // after another message, so the usual leading system messages keep their encoding.
            if (!leading)
            {
                w.WriteInt64(ChatConstants.Fingerprint.Tags.SystemIndex, i);
            }

            w.WriteString(ChatConstants.Fingerprint.Tags.SystemRole, message.Role.Value);
            w.WriteString(ChatConstants.Fingerprint.Tags.SystemAuthor, message.AuthorName);
            w.WriteStringList(ChatConstants.Fingerprint.Tags.SystemText, message.Contents?.OfType<TextContent>().Select(t => t.Text ?? string.Empty).ToArray() ?? []);
            if (message.Contents is { } contents && contents.Any(c => c is not TextContent))
            {
                WriteContents(w, ChatConstants.Fingerprint.Tags.SystemContent, contents, skipText: false);
            }
        }
    }

    private static void WriteFormat(ICanonicalWriter w, ChatResponseFormat? format)
    {
        switch (format)
        {
            case null:
                w.WriteString(ChatConstants.Fingerprint.Tags.Format, null);
                break;
            case ChatResponseFormatJson json when json.Schema is { } schema:
                w.WriteString(ChatConstants.Fingerprint.Tags.Format, ChatConstants.Fingerprint.Values.FormatSchema);
                w.WriteString(ChatConstants.Fingerprint.Tags.FormatName, json.SchemaName);
                w.WriteString(ChatConstants.Fingerprint.Tags.FormatDescription, json.SchemaDescription);
                w.WriteJson(ChatConstants.Fingerprint.Tags.FormatSchema, schema);
                break;
            case ChatResponseFormatJson:
                w.WriteString(ChatConstants.Fingerprint.Tags.Format, ChatConstants.Fingerprint.Values.FormatJson);
                break;
            case ChatResponseFormatText:
                w.WriteString(ChatConstants.Fingerprint.Tags.Format, ChatConstants.Fingerprint.Values.FormatText);
                break;
            default:
                w.WriteString(ChatConstants.Fingerprint.Tags.Format, ChatConstants.Fingerprint.Values.FormatUnknownPrefix + format.GetType().FullName);
                break;
        }
    }

    private static void WriteTools(ICanonicalWriter w, ChatOptions? options)
    {
        if (options is null || ((options.Tools is null || options.Tools.Count == 0) && options.ToolMode is null or NoneChatToolMode && options.AllowMultipleToolCalls is null))
        {
            w.WriteString(ChatConstants.Fingerprint.Tags.Tools, ChatConstants.Fingerprint.Values.NoTools);
            return;
        }

        // Only reachable when the Tools bypass toggle was disabled: the tools must still isolate entries.
        w.WriteString(ChatConstants.Fingerprint.Tags.Tools, ChatConstants.Fingerprint.Values.ToolsPresent);
        AITool[] tools = options.Tools?.OrderBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Description, StringComparer.Ordinal).ToArray() ?? [];
        w.WriteInt64(ChatConstants.Fingerprint.Tags.ToolsCount, tools.Length);
        foreach (AITool tool in tools)
        {
            if (tool is not AIFunctionDeclaration declaration)
            {
                // A hosted tool keeps its settings in properties this version does not know: two different tools would look the same.
                w.MarkUnavailable();
                return;
            }

            w.WriteString(ChatConstants.Fingerprint.Tags.ToolType, tool.GetType().FullName);
            w.WriteString(ChatConstants.Fingerprint.Tags.ToolName, tool.Name);
            w.WriteString(ChatConstants.Fingerprint.Tags.ToolDescription, tool.Description);
            w.WriteJson(ChatConstants.Fingerprint.Tags.ToolSchema, declaration.JsonSchema);
        }
        w.WriteString(ChatConstants.Fingerprint.Tags.ToolsMode, options.ToolMode?.GetType().Name);
        w.WriteString(ChatConstants.Fingerprint.Tags.ToolsRequired, (options.ToolMode as RequiredChatToolMode)?.RequiredFunctionName);
        w.WriteBool(ChatConstants.Fingerprint.Tags.ToolsMultiple, options.AllowMultipleToolCalls);
    }

    // Written only when it is set, so every other request keeps its fingerprint.
    private static void WriteReasoning(ICanonicalWriter w, ReasoningOptions? reasoning)
    {
        if (reasoning is null)
        {
            return;
        }

        // A setting this version does not know may change the answer.
        if (Array.Exists(s_newReasoningProperties, p => p.GetValue(reasoning) is not null))
        {
            w.MarkUnavailable();
            return;
        }

        w.WriteInt64(ChatConstants.Fingerprint.Tags.ReasoningEffort, (long?)reasoning.Effort);
        w.WriteInt64(ChatConstants.Fingerprint.Tags.ReasoningOutput, (long?)reasoning.Output);
    }

    // Only reachable when the multi-turn or non-text bypass toggles were disabled: everything except the question must still isolate entries.
    // Every field is length-prefixed through the canonical writer, so no text can forge a field boundary.
    private static void WriteHistory(ICanonicalWriter w, ChatRequestView request)
    {
        bool trivial = true;
        int nonSystem = 0;
        foreach (ChatMessage message in request.Messages)
        {
            if (!ChatRequestView.IsSystemRole(message.Role))
            {
                nonSystem++;
                trivial &= message.Contents is null || message.Contents.All(c => c is TextContent);
            }
        }

        // The ordinary single-turn text request writes an absent history, so enabling the other toggles never changes its fingerprint.
        if (trivial && nonSystem <= 1)
        {
            w.WriteStringList(ChatConstants.Fingerprint.Tags.History, null);
            return;
        }

        w.WriteStringList(ChatConstants.Fingerprint.Tags.History, []);
        w.WriteInt64(ChatConstants.Fingerprint.Tags.HistoryMessages, nonSystem);
        for (int i = 0; i < request.Messages.Count; i++)
        {
            ChatMessage message = request.Messages[i];
            if (ChatRequestView.IsSystemRole(message.Role))
            {
                continue;
            }

            w.WriteInt64(ChatConstants.Fingerprint.Tags.HistoryIndex, i);
            w.WriteString(ChatConstants.Fingerprint.Tags.HistoryRole, message.Role.Value);
            w.WriteString(ChatConstants.Fingerprint.Tags.HistoryAuthor, message.AuthorName);
            bool isQuestion = i == request.QuestionMessageIndex;
            w.WriteBool(ChatConstants.Fingerprint.Tags.HistoryQuestion, isQuestion);
            WriteContents(w, ChatConstants.Fingerprint.Tags.HistoryContent, message.Contents, skipText: isQuestion);
        }
    }

    private static void WriteContents(ICanonicalWriter w, string tag, IList<AIContent>? contents, bool skipText)
    {
        w.WriteInt64(tag + ChatConstants.Fingerprint.Suffixes.Contents, contents?.Count);
        if (contents is null)
        {
            return;
        }

        foreach (AIContent content in contents)
        {
            switch (content)
            {
                case TextContent text:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Text);
                    if (!skipText)
                    {
                        w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Text, text.Text);
                    }

                    break;
                case TextReasoningContent reasoning:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Reasoning);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Text, reasoning.Text);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Protected, reasoning.ProtectedData);
                    break;
                case UriContent uri:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Uri);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Uri, uri.Uri?.OriginalString);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Media, uri.MediaType);
                    break;
                case DataContent data:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Data);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Media, data.MediaType);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Sha256, Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data.Data.Span)));
                    break;
                case FunctionCallContent call:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Call);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Name, call.Name);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.CallId, call.CallId);
                    WriteValue(w, tag + ChatConstants.Fingerprint.Suffixes.Args, call.Arguments);
                    break;
                case FunctionResultContent result:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Result);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.CallId, result.CallId);
                    WriteValue(w, tag + ChatConstants.Fingerprint.Suffixes.Result, result.Result);
                    break;
                case HostedFileContent file:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.File);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Id, file.FileId);
                    break;
                case HostedVectorStoreContent store:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.VectorStore);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Id, store.VectorStoreId);
                    break;
                case ErrorContent error:
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Kind, ChatConstants.Fingerprint.Kinds.Error);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Message, error.Message);
                    w.WriteString(tag + ChatConstants.Fingerprint.Suffixes.Code, error.ErrorCode);
                    WriteValue(w, tag + ChatConstants.Fingerprint.Suffixes.Details, error.Details);
                    break;
                default:
                    // A content type this version does not understand may change the answer: never hash only its type name.
                    w.MarkUnavailable();
                    break;
            }
        }
    }

    private static void WriteValue(ICanonicalWriter w, string tag, object? value)
    {
        if (value is null)
        {
            w.WriteJson(tag, null);
            return;
        }

        try
        {
            JsonElement element = value is JsonElement existing ? existing : JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions);
            w.WriteJson(tag, element);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            w.MarkUnavailable();
        }
    }

    // Only reachable when the matching bypass toggles were disabled. Written only when present, so the default encoding is unchanged.
    private static void WriteConversationState(ICanonicalWriter w, ChatRequestView request)
    {
        SemdisChatBypassToggles bypass = request.Settings.Bypass;
        ChatOptions? options = request.Options;
        if (!bypass.ConversationId && options?.ConversationId is { } conversationId)
        {
            w.WriteString(ChatConstants.Fingerprint.Tags.ConversationId, conversationId);
        }

        if (!bypass.BackgroundResponses && options is not null)
        {
            if (options.AllowBackgroundResponses is { } background)
            {
                w.WriteBool(ChatConstants.Fingerprint.Tags.Background, background);
            }

            if (options.ContinuationToken is { } token)
            {
                w.WriteString(ChatConstants.Fingerprint.Tags.Continuation, Convert.ToBase64String(token.ToBytes().Span));
            }
        }
    }

    private void WriteTrusted(ICanonicalWriter w, ChatRequestView request)
    {
        var options = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        if (request.Options?.AdditionalProperties is { } optionProperties)
        {
            foreach (KeyValuePair<string, object?> pair in optionProperties)
            {
                if (_builtIn.IsTrusted(pair.Key, request, request.Settings, _adapters))
                {
                    options[pair.Key] = pair.Value;
                }
            }
        }

        w.WriteInt64(ChatConstants.Fingerprint.Tags.TrustedOptions, options.Count);
        foreach (KeyValuePair<string, object?> pair in options)
        {
            w.WriteString(ChatConstants.Fingerprint.Tags.TrustedOptionsKey, pair.Key);
            WriteValue(w, ChatConstants.Fingerprint.Tags.TrustedOptionsValue, pair.Value);
        }

        // Message-level values are written per message (index, key, value), so which message carried which value is preserved.
        var messages = new List<(int Message, string Key, object? Value)>();
        var contents = new List<(int Message, int Content, string Key, object? Value)>();
        for (int i = 0; i < request.Messages.Count; i++)
        {
            ChatMessage message = request.Messages[i];
            foreach (KeyValuePair<string, object?> pair in TrustedSorted(message.AdditionalProperties, request))
            {
                messages.Add((i, pair.Key, pair.Value));
            }

            for (int j = 0; j < (message.Contents?.Count ?? 0); j++)
            {
                foreach (KeyValuePair<string, object?> pair in TrustedSorted(message.Contents![j].AdditionalProperties, request))
                {
                    contents.Add((i, j, pair.Key, pair.Value));
                }
            }
        }

        w.WriteInt64(ChatConstants.Fingerprint.Tags.TrustedMessages, messages.Count);
        foreach ((int index, string key, object? value) in messages)
        {
            w.WriteInt64(ChatConstants.Fingerprint.Tags.TrustedMessagesIndex, index);
            w.WriteString(ChatConstants.Fingerprint.Tags.TrustedMessagesKey, key);
            WriteValue(w, ChatConstants.Fingerprint.Tags.TrustedMessagesValue, value);
        }

        if (contents.Count > 0)
        {
            w.WriteInt64(ChatConstants.Fingerprint.Tags.TrustedContents, contents.Count);
            foreach ((int index, int content, string key, object? value) in contents)
            {
                w.WriteInt64(ChatConstants.Fingerprint.Tags.TrustedContentsIndex, index);
                w.WriteInt64(ChatConstants.Fingerprint.Tags.TrustedContentsContent, content);
                w.WriteString(ChatConstants.Fingerprint.Tags.TrustedContentsKey, key);
                WriteValue(w, ChatConstants.Fingerprint.Tags.TrustedContentsValue, value);
            }
        }
    }

    private SortedDictionary<string, object?> TrustedSorted(IDictionary<string, object?>? properties, ChatRequestView request)
    {
        var sorted = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        if (properties is not null)
        {
            foreach (KeyValuePair<string, object?> pair in properties)
            {
                if (_builtIn.IsTrusted(pair.Key, request, request.Settings, _adapters))
                {
                    sorted[pair.Key] = pair.Value;
                }
            }
        }

        return sorted;
    }
}
