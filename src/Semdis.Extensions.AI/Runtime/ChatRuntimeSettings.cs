using Semdis.Extensions.AI.Options;

namespace Semdis.Extensions.AI.Runtime;

/// <summary>An immutable snapshot of the options in force. Read once per request, so an in-flight request keeps its snapshot.</summary>
/// <param name="options">A private copy of the options.</param>
public class ChatRuntimeSettings(SemdisChatOptions options)
{
    /// <summary>Gets a private copy of the options. Never mutated after construction.</summary>
    public SemdisChatOptions Options { get; } = options;

    /// <summary>Gets the mode in force.</summary>
    public SemdisChatMode Mode => Options.Mode;
}
