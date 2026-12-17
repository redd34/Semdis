using Microsoft.Extensions.Options;

namespace Semdis.Extensions.AI.Tests.Support;

/// <summary>An options monitor tests can change at run time, to exercise live reload.</summary>
internal sealed class MutableOptionsMonitor(SemdisChatOptions initial) : IOptionsMonitor<SemdisChatOptions>
{
    private readonly List<Action<SemdisChatOptions, string?>> _listeners = [];
    private SemdisChatOptions _current = initial;

    public SemdisChatOptions CurrentValue => _current;

    public Exception? ThrowOnGet { get; set; }

    public SemdisChatOptions Get(string? name) => ThrowOnGet is { } ex ? throw ex : _current;

    public IDisposable? OnChange(Action<SemdisChatOptions, string?> listener)
    {
        _listeners.Add(listener);
        return null;
    }

    public void Set(SemdisChatOptions options, string? name = null)
    {
        _current = options;
        foreach (Action<SemdisChatOptions, string?> listener in _listeners.ToArray())
        {
            listener(options, name);
        }
    }
}
