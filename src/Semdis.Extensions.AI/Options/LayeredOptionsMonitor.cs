using Microsoft.Extensions.Options;

namespace Semdis;

/// <summary>An options monitor that applies code adjustments over an optional inner monitor (configuration binding) or over defaults (no dependency injection).</summary>
internal sealed class LayeredOptionsMonitor(IOptionsMonitor<SemdisChatOptions>? inner, string name, IReadOnlyList<Action<SemdisChatOptions>> actions) : IOptionsMonitor<SemdisChatOptions>
{
    public SemdisChatOptions CurrentValue => Get(name);

    public SemdisChatOptions Get(string? optionsName)
    {
        SemdisChatOptions options = inner?.Get(optionsName ?? name).Clone() ?? new SemdisChatOptions();
        foreach (Action<SemdisChatOptions> action in actions)
        {
            action(options);
        }

        return options;
    }

    public IDisposable? OnChange(Action<SemdisChatOptions, string?> listener) => inner?.OnChange(listener);
}
