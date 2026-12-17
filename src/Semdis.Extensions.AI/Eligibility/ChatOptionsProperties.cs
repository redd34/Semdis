using System.Collections.Concurrent;
using System.Reflection;
using Microsoft.Extensions.AI;
using Semdis.Extensions.AI.Constants;
using Semdis.Extensions.AI.Interfaces;

namespace Semdis.Extensions.AI.Eligibility;

/// <summary>The <see cref="ChatOptions"/> properties this version of Semdis has made a decision about (hashed into the fingerprint or covered by a bypass rule).</summary>
public class ChatOptionsProperties : IChatOptionsPropertyCatalog
{
    private readonly ConcurrentDictionary<Type, PropertyInfo[]> _unknown = new();

    /// <summary>Gets the shared instance, which keeps one process-wide cache of unknown properties.</summary>
    public static ChatOptionsProperties Default { get; } = new();

    /// <inheritdoc/>
    public IReadOnlyList<string> Known { get; } = Array.AsReadOnly(ChatConstants.KnownChatOptions.Properties);

    /// <inheritdoc/>
    public PropertyInfo[] UnknownOf(Type optionsType) => _unknown.GetOrAdd(optionsType, static (type, known) =>
        [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0 && p.CanRead && !known.Contains(p.Name, StringComparer.Ordinal))], Known);
}
