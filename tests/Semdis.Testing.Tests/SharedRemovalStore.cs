using System.Collections.Concurrent;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>Deliberately broken: removals of one entry that overlap all report the first one's result, so each caller thinks it removed it.</summary>
public class SharedRemovalStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static readonly TimeSpan s_window = TimeSpan.FromMilliseconds(100);

    private readonly ConcurrentDictionary<(CacheScope Scope, Guid Id), Lazy<Task<bool>>> _removing = new();

    public override async ValueTask<bool> RemoveAsync(CacheScope scope, Guid entryId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lazy<Task<bool>> removal = _removing.GetOrAdd((scope, entryId), _ => new Lazy<Task<bool>>(async () =>
        {
            bool removed = await Inner.RemoveAsync(scope, entryId, cancellationToken);
            await Task.Delay(s_window, cancellationToken);
            return removed;
        }));
        try
        {
            return await removal.Value;
        }
        finally
        {
            _removing.TryRemove((scope, entryId), out _);
        }
    }
}
