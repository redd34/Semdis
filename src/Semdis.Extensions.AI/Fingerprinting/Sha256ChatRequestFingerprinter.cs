using System.Text;
using System.Text.Json;
using Microsoft.Extensions.AI;

namespace Semdis;

/// <summary>
/// The default fingerprinter: <c>chatctx-v1:</c> plus the SHA-256 of a binary canonical form of everything that can change the answer.
/// </summary>
/// <remarks>
/// The question, tenant, authorization, knowledge revision and embedding identity are deliberately not hashed: the question is the cache key, the other three are separate
/// scope fields (so they can be invalidated per scope), and the embedding identity is already folded into the cache scope. JSON schemas are canonicalised
/// (sorted keys, no whitespace) but this is not RFC 8785; formatting differences only cause a false miss, never a false hit.
/// </remarks>
public sealed class Sha256ChatRequestFingerprinter : IChatRequestFingerprinter
{
    private const string Prefix = "chatctx-v1:";
    private static readonly byte[] s_domain = Encoding.ASCII.GetBytes("Semdis.ChatRequestContext\0v1\0");

    private readonly IFingerprintContributor[] _contributors;
    private readonly IChatProviderAdapter[] _adapters;

    /// <summary>Initializes a new instance of the <see cref="Sha256ChatRequestFingerprinter"/> class.</summary>
    /// <param name="contributors">Extra contributors, including provider adapters. Applied in ordinal name order.</param>
    public Sha256ChatRequestFingerprinter(IEnumerable<IFingerprintContributor>? contributors = null)
    {
        _contributors = (contributors ?? []).OrderBy(c => c.Name, StringComparer.Ordinal).ToArray();
        _adapters = _contributors.OfType<IChatProviderAdapter>().ToArray();
        string? duplicate = _contributors.GroupBy(c => c.Name, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1)?.Key;
        if (duplicate is not null)
        {
            throw new ArgumentException($"Two fingerprint contributors are named '{duplicate}'.", nameof(contributors));
        }
    }

    /// <inheritdoc/>
    public int Version => 1;

    /// <inheritdoc/>
    public bool TryCompute(ChatRequestView request, EmbedderIdentity embedder, out ChatFingerprint fingerprint)
    {
        ArgumentNullException.ThrowIfNull(request);
        fingerprint = default;
        CanonicalWriter w = new CanonicalWriter();
        w.WriteRaw(s_domain);
        SemdisChatOptions settings = request.Settings;
        ChatOptions? options = request.Options;
        ChatClientMetadata? metadata = request.ClientMetadata;

        w.WriteInt64("v", 1);
        w.WriteString("provider", settings.ProviderIdentityOverride ?? metadata?.ProviderName);
        w.WriteString("endpoint", NormalizeEndpoint(metadata?.ProviderUri));
        w.WriteString("model", request.ModelId);
        w.WriteString("instructions", options?.Instructions);
        WriteSystem(w, request);
        w.WriteString("user.author", request.QuestionMessageIndex >= 0 ? request.Messages[request.QuestionMessageIndex].AuthorName : null);
        WriteFormat(w, options?.ResponseFormat);
        w.WriteDouble("temperature", options?.Temperature);
        w.WriteDouble("topP", options?.TopP);
        w.WriteInt64("topK", options?.TopK);
        w.WriteInt64("maxOutputTokens", options?.MaxOutputTokens);
        w.WriteDouble("frequencyPenalty", options?.FrequencyPenalty);
        w.WriteDouble("presencePenalty", options?.PresencePenalty);
        w.WriteInt64("seed", options?.Seed);
        w.WriteStringList("stop", options?.StopSequences is { } stop ? stop.OrderBy(s => s, StringComparer.Ordinal).ToArray() : null);
        WriteTools(w, options);
        WriteConversationState(w, request);
        w.WriteString("salt", settings.FingerprintSalt);
        WriteHistory(w, request);
        WriteTrusted(w, request);

        foreach (IFingerprintContributor contributor in _contributors)
        {
            if (contributor is IChatProviderAdapter adapter && !adapter.AppliesTo(metadata))
            {
                continue;
            }

            w.WriteString("contrib", contributor.Name);
            contributor.Contribute(request, w.ForContributor(contributor.Name));
        }

        if (w.Unavailable)
        {
            return false;
        }

        fingerprint = new ChatFingerprint(1, Prefix + w.Hash());
        return true;
    }

    private static string? NormalizeEndpoint(Uri? uri)
    {
        if (uri is null)
        {
            return null;
        }

        return uri.IsAbsoluteUri
            ? $"{uri.Scheme.ToLowerInvariant()}://{uri.Host.ToLowerInvariant()}:{uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture)}{uri.AbsolutePath}"
            : uri.OriginalString.Split('?', '#')[0];
    }

    private static void WriteSystem(CanonicalWriter w, ChatRequestView request)
    {
        int count = 0;
        foreach (ChatMessage message in request.Messages)
        {
            if (ChatRequestView.IsSystemRole(message.Role))
            {
                count++;
            }
        }

        w.WriteInt64("system", count);
        foreach (ChatMessage message in request.Messages)
        {
            if (!ChatRequestView.IsSystemRole(message.Role))
            {
                continue;
            }

            w.WriteString("system.role", message.Role.Value);
            w.WriteString("system.author", message.AuthorName);
            w.WriteStringList("system.text", message.Contents?.OfType<TextContent>().Select(t => t.Text ?? string.Empty).ToArray() ?? []);
            if (message.Contents is { } contents && contents.Any(c => c is not TextContent))
            {
                WriteContents(w, "system.content", contents, skipText: false);
            }
        }
    }

    private static void WriteFormat(CanonicalWriter w, ChatResponseFormat? format)
    {
        switch (format)
        {
            case null:
                w.WriteString("format", null);
                break;
            case ChatResponseFormatJson json when json.Schema is { } schema:
                w.WriteString("format", "schema");
                w.WriteString("format.name", json.SchemaName);
                w.WriteString("format.description", json.SchemaDescription);
                w.WriteJson("format.schema", schema);
                break;
            case ChatResponseFormatJson:
                w.WriteString("format", "json");
                break;
            case ChatResponseFormatText:
                w.WriteString("format", "text");
                break;
            default:
                w.WriteString("format", "unknown:" + format.GetType().FullName);
                break;
        }
    }

    private static void WriteTools(CanonicalWriter w, ChatOptions? options)
    {
        if (options is null || ((options.Tools is null || options.Tools.Count == 0) && options.ToolMode is null or NoneChatToolMode && options.AllowMultipleToolCalls is null))
        {
            w.WriteString("tools", "<no-tools>");
            return;
        }

        // Only reachable when the Tools bypass toggle was disabled: the tools must still isolate entries.
        w.WriteString("tools", "<tools>");
        AITool[] tools = options.Tools?.OrderBy(t => t.Name, StringComparer.Ordinal).ThenBy(t => t.Description, StringComparer.Ordinal).ToArray() ?? [];
        w.WriteInt64("tools.count", tools.Length);
        foreach (AITool tool in tools)
        {
            w.WriteString("tool.type", tool.GetType().FullName);
            w.WriteString("tool.name", tool.Name);
            w.WriteString("tool.description", tool.Description);
            w.WriteJson("tool.schema", tool is AIFunctionDeclaration declaration ? declaration.JsonSchema : null);
        }
        w.WriteString("tools.mode", options.ToolMode?.GetType().Name);
        w.WriteString("tools.required", (options.ToolMode as RequiredChatToolMode)?.RequiredFunctionName);
        w.WriteBool("tools.multiple", options.AllowMultipleToolCalls);
    }

    // Only reachable when the multi-turn or non-text bypass toggles were disabled: everything except the question must still isolate entries.
    // Every field is length-prefixed through the canonical writer, so no text can forge a field boundary.
    private static void WriteHistory(CanonicalWriter w, ChatRequestView request)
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
            w.WriteStringList("history", null);
            return;
        }

        w.WriteStringList("history", []);
        w.WriteInt64("history.messages", nonSystem);
        for (int i = 0; i < request.Messages.Count; i++)
        {
            ChatMessage message = request.Messages[i];
            if (ChatRequestView.IsSystemRole(message.Role))
            {
                continue;
            }

            w.WriteInt64("h.index", i);
            w.WriteString("h.role", message.Role.Value);
            w.WriteString("h.author", message.AuthorName);
            bool isQuestion = i == request.QuestionMessageIndex;
            w.WriteBool("h.question", isQuestion);
            WriteContents(w, "h", message.Contents, skipText: isQuestion);
        }
    }

    private static void WriteContents(CanonicalWriter w, string tag, IList<AIContent>? contents, bool skipText)
    {
        w.WriteInt64(tag + ".contents", contents?.Count);
        if (contents is null)
        {
            return;
        }

        foreach (AIContent content in contents)
        {
            switch (content)
            {
                case TextContent text:
                    w.WriteString(tag + ".kind", "text");
                    if (!skipText)
                    {
                        w.WriteString(tag + ".text", text.Text);
                    }

                    break;
                case TextReasoningContent reasoning:
                    w.WriteString(tag + ".kind", "reasoning");
                    w.WriteString(tag + ".text", reasoning.Text);
                    w.WriteString(tag + ".protected", reasoning.ProtectedData);
                    break;
                case UriContent uri:
                    w.WriteString(tag + ".kind", "uri");
                    w.WriteString(tag + ".uri", uri.Uri?.OriginalString);
                    w.WriteString(tag + ".media", uri.MediaType);
                    break;
                case DataContent data:
                    w.WriteString(tag + ".kind", "data");
                    w.WriteString(tag + ".media", data.MediaType);
                    w.WriteString(tag + ".sha256", Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(data.Data.Span)));
                    break;
                case FunctionCallContent call:
                    w.WriteString(tag + ".kind", "call");
                    w.WriteString(tag + ".name", call.Name);
                    w.WriteString(tag + ".callId", call.CallId);
                    WriteValue(w, tag + ".args", call.Arguments);
                    break;
                case FunctionResultContent result:
                    w.WriteString(tag + ".kind", "result");
                    w.WriteString(tag + ".callId", result.CallId);
                    WriteValue(w, tag + ".result", result.Result);
                    break;
                case HostedFileContent file:
                    w.WriteString(tag + ".kind", "file");
                    w.WriteString(tag + ".id", file.FileId);
                    break;
                case HostedVectorStoreContent store:
                    w.WriteString(tag + ".kind", "vectorstore");
                    w.WriteString(tag + ".id", store.VectorStoreId);
                    break;
                case ErrorContent error:
                    w.WriteString(tag + ".kind", "error");
                    w.WriteString(tag + ".message", error.Message);
                    w.WriteString(tag + ".code", error.ErrorCode);
                    WriteValue(w, tag + ".details", error.Details);
                    break;
                default:
                    // A content type this version does not understand may change the answer: never hash only its type name.
                    w.MarkUnavailable();
                    break;
            }
        }
    }

    private static void WriteValue(CanonicalWriter w, string tag, object? value)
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
    private static void WriteConversationState(CanonicalWriter w, ChatRequestView request)
    {
        SemdisChatBypassToggles bypass = request.Settings.Bypass;
        ChatOptions? options = request.Options;
        if (!bypass.ConversationId && options?.ConversationId is { } conversationId)
        {
            w.WriteString("conversationId", conversationId);
        }

        if (!bypass.BackgroundResponses && options is not null)
        {
            if (options.AllowBackgroundResponses is { } background)
            {
                w.WriteBool("background", background);
            }

            if (options.ContinuationToken is { } token)
            {
                w.WriteString("continuation", Convert.ToBase64String(token.ToBytes().Span));
            }
        }
    }

    private void WriteTrusted(CanonicalWriter w, ChatRequestView request)
    {
        var options = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        if (request.Options?.AdditionalProperties is { } optionProperties)
        {
            foreach (KeyValuePair<string, object?> pair in optionProperties)
            {
                if (BuiltInChatBypassRules.IsTrusted(pair.Key, request, request.Settings, _adapters))
                {
                    options[pair.Key] = pair.Value;
                }
            }
        }

        w.WriteInt64("trusted.options", options.Count);
        foreach (KeyValuePair<string, object?> pair in options)
        {
            w.WriteString("trusted.options.key", pair.Key);
            WriteValue(w, "trusted.options.value", pair.Value);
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

        w.WriteInt64("trusted.messages", messages.Count);
        foreach ((int index, string key, object? value) in messages)
        {
            w.WriteInt64("trusted.messages.index", index);
            w.WriteString("trusted.messages.key", key);
            WriteValue(w, "trusted.messages.value", value);
        }

        if (contents.Count > 0)
        {
            w.WriteInt64("trusted.contents", contents.Count);
            foreach ((int index, int content, string key, object? value) in contents)
            {
                w.WriteInt64("trusted.contents.index", index);
                w.WriteInt64("trusted.contents.content", content);
                w.WriteString("trusted.contents.key", key);
                WriteValue(w, "trusted.contents.value", value);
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
                if (BuiltInChatBypassRules.IsTrusted(pair.Key, request, request.Settings, _adapters))
                {
                    sorted[pair.Key] = pair.Value;
                }
            }
        }

        return sorted;
    }
}
