using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.AI;

namespace Semdis;

/// <summary>The <see cref="ChatOptions"/> properties this version of Semdis has made a decision about (hashed into the fingerprint or covered by a bypass rule).</summary>
internal static class ChatOptionsProperties
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> s_unknown = new();

    public static readonly string[] Known =
    [
        "AdditionalProperties", "AllowBackgroundResponses", "AllowMultipleToolCalls", "ContinuationToken", "ConversationId", "FrequencyPenalty", "Instructions",
        "MaxOutputTokens", "ModelId", "PresencePenalty", "RawRepresentationFactory", "ResponseFormat", "Seed", "StopSequences", "Temperature", "ToolMode", "Tools", "TopK", "TopP",
    ];

    public static PropertyInfo[] UnknownOf(Type optionsType) => s_unknown.GetOrAdd(optionsType, static type =>
        [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead && !Known.Contains(p.Name, StringComparer.Ordinal))]);
}
