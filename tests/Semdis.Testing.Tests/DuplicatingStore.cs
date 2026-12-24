using System.Collections.Concurrent;
using System.Globalization;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Testing.Tests;

/// <summary>
/// Deliberately broken: looks for the row of a question and then inserts in a second step, so writes of one question that run at
/// once each insert a row of their own.
/// </summary>
public class DuplicatingStore(ISemdisStore inner) : DelegatingStore(inner)
{
    private static readonly TimeSpan s_gap = TimeSpan.FromMilliseconds(20);

    private readonly ConcurrentDictionary<(CacheScope Scope, string Question), int> _writing = new();

    public override async ValueTask<CacheEntry> StoreAsync(CacheScope scope, string question, CachedResponse response, ReadOnlyMemory<float> embedding, CacheEntryOptions? options = null, CancellationToken cancellationToken = default)
    {
        if (scope is null || question is null)
        {
            return await base.StoreAsync(scope!, question!, response, embedding, options, cancellationToken);
        }

        int others = _writing.AddOrUpdate((scope, question), 0, (_, count) => count + 1);
        try
        {
            await Task.Delay(s_gap, cancellationToken);
            string row = others == 0 ? question : question + others.ToString(CultureInfo.InvariantCulture);
            return await base.StoreAsync(scope, row, response, embedding, options, cancellationToken);
        }
        finally
        {
            _writing.AddOrUpdate((scope, question), 0, (_, count) => count - 1);
            _writing.TryRemove(KeyValuePair.Create((scope, question), -1));
        }
    }
}
