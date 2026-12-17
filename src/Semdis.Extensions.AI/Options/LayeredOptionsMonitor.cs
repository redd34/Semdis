using Microsoft.Extensions.Options;

namespace Semdis.Extensions.AI.Options;

/// <summary>An options monitor that applies code adjustments over an optional inner monitor (configuration binding) or over defaults (no dependency injection).</summary>
/// <param name="inner">The monitor to layer over, or <see langword="null"/> for defaults.</param>
/// <param name="defaultName">The options name used when none is given.</param>
/// <param name="actions">The code adjustments, applied in order.</param>
public class LayeredOptionsMonitor(IOptionsMonitor<SemdisChatOptions>? inner, string defaultName, IReadOnlyList<Action<SemdisChatOptions>> actions) : IOptionsMonitor<SemdisChatOptions>
{
    /// <inheritdoc/>
    public SemdisChatOptions CurrentValue => Get(defaultName);

    /// <inheritdoc/>
    public SemdisChatOptions Get(string? name)
    {
        SemdisChatOptions options = inner?.Get(name ?? defaultName).Clone() ?? new SemdisChatOptions();
        foreach (Action<SemdisChatOptions> action in actions)
        {
            action(options);
        }

        return options;
    }

    /// <inheritdoc/>
    public IDisposable? OnChange(Action<SemdisChatOptions, string?> listener) => inner?.OnChange(listener);
}
