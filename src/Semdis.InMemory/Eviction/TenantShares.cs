using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Semdis.Abstractions.Results;
using Semdis.InMemory.Constants;

namespace Semdis.InMemory.Eviction;

/// <summary>
/// Counts what each tenant holds, so that a tenant over <see cref="InMemoryStoreOptions.MaxTenantShare"/> can be made to
/// evict its own entries. Exists only when that option is set.
/// </summary>
internal sealed class TenantShares
{
    // Tenant ids are unbounded, so only tenants with entries are here: the usage of a tenant closes with its last entry, under
    // its own lock. A writer that still finds a closed usage takes it out itself, so it never waits for the thread that closed it.
    private readonly ConcurrentDictionary<string, TenantUsage> _tenants = new(StringComparer.Ordinal);
    private readonly Func<string, TenantUsage> _createUsage;
    private long _entriesWithinShares;
    private long _bytesWithinShares;

    private TenantShares(long? maxEntries, long? maxBytes)
    {
        MaxEntries = maxEntries ?? long.MaxValue;
        MaxBytes = maxBytes ?? long.MaxValue;
        _createUsage = _ => new TenantUsage(this);
    }

    /// <summary>Gets the most entries one tenant may hold; <see cref="long.MaxValue"/> for no limit.</summary>
    public long MaxEntries { get; }

    /// <summary>Gets the most estimated bytes one tenant may hold; <see cref="long.MaxValue"/> for no limit.</summary>
    public long MaxBytes { get; }

    /// <summary>
    /// Gets the entries of all tenants together, where a tenant over its share counts for its share only: the writer that took it
    /// over is about to evict the rest from that same tenant.
    /// </summary>
    public long EntriesWithinShares => Volatile.Read(ref _entriesWithinShares);

    /// <summary>Gets the estimated bytes of all tenants together, counted like <see cref="EntriesWithinShares"/>.</summary>
    public long BytesWithinShares => Volatile.Read(ref _bytesWithinShares);

    /// <summary>Gets the number of tenants with accounting. For tests.</summary>
    public int TenantCount => _tenants.Count;

    /// <summary>Creates the accounting that <paramref name="options"/> asks for, or returns <see langword="null"/> when it asks for none.</summary>
    /// <exception cref="ArgumentException">There is no limit to take a share of, or the share is less than one entry.</exception>
    public static TenantShares? Create(InMemoryStoreOptions options)
    {
        if (options.MaxTenantShare is not { } share)
        {
            return null;
        }

        if (options.MaxEntries is null && options.MaxBytes is null)
        {
            throw new ArgumentException(InMemoryConstants.Messages.MaxTenantShareNeedsLimit, nameof(options));
        }

        long? maxEntries = ShareOf(options.MaxEntries, share);
        return maxEntries is 0
            ? throw new ArgumentException(InMemoryConstants.Messages.MaxTenantShareBelowOneEntry, nameof(options))
            : new TenantShares(maxEntries, ShareOf(options.MaxBytes, share));
    }

    // Rounds before it cuts off the fraction, because 100 * 0.29 is 28.999999999999996 as a double, which would cost the tenant an entry.
    private static long? ShareOf(long? limit, double share) =>
        limit is { } all ? (long)Math.Round(all * share, InMemoryConstants.EvictionQueue.TenantShareDecimals) : null;

    /// <summary>Counts a new entry. Caller holds the entry's partition write lock.</summary>
    public void Add(CacheEntry entry)
    {
        string tenant = entry.Scope.TenantId;
        while (true)
        {
            TenantUsage usage = _tenants.GetOrAdd(tenant, _createUsage);
            if (usage.TryAdd(entry))
            {
                return;
            }

            Forget(tenant, usage);
        }
    }

    /// <summary>Stops counting an entry that was unlinked. Caller holds the entry's partition write lock.</summary>
    public void Remove(CacheEntry entry)
    {
        string tenant = entry.Scope.TenantId;
        TenantUsage usage = _tenants[tenant]; // always there: it still counts this entry
        if (usage.Remove(entry))
        {
            Forget(tenant, usage);
        }
    }

    /// <summary>Adds the change of one tenant to the totals. Caller holds the lock of that tenant's usage.</summary>
    public void AddWithinShares(long entries, long bytes)
    {
        Interlocked.Add(ref _entriesWithinShares, entries);
        Interlocked.Add(ref _bytesWithinShares, bytes);
    }

    /// <summary>Returns the tenant's usage, or <see langword="null"/> when it holds nothing.</summary>
    public TenantUsage? Find(string tenantId) => _tenants.GetValueOrDefault(tenantId);

    /// <summary>Drops the queue slots of removed entries.</summary>
    public void Compact()
    {
        foreach (KeyValuePair<string, TenantUsage> pair in _tenants)
        {
            pair.Value.Clock.Compact();
        }
    }

    /// <summary>Returns whether the current thread holds any lock of the accounting. For tests.</summary>
    public bool IsAnyLockHeldByCurrentThread()
    {
        foreach (KeyValuePair<string, TenantUsage> pair in _tenants)
        {
            if (pair.Value.IsLockHeldByCurrentThread)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Checks the accounting against the entries the store holds. For tests; call only when no other thread is using the store.</summary>
    public void Validate(IEnumerable<CacheEntry> entries)
    {
        var expected = new Dictionary<string, (int Count, long Bytes)>(StringComparer.Ordinal);
        foreach (CacheEntry entry in entries)
        {
            ref (int Count, long Bytes) held = ref CollectionsMarshal.GetValueRefOrAddDefault(expected, entry.Scope.TenantId, out _);
            held.Count++;
            held.Bytes += entry.EstimatedBytes;
        }

        long entriesWithinShares = 0;
        long bytesWithinShares = 0;
        bool matches = expected.Count == _tenants.Count;
        foreach ((string tenant, (int count, long bytes)) in expected)
        {
            matches &= Find(tenant) is { } usage && usage.Count == count && usage.Bytes == bytes && usage.Clock.Length >= count;
            entriesWithinShares += Math.Min(count, MaxEntries);
            bytesWithinShares += Math.Min(bytes, MaxBytes);
        }

        if (!matches || entriesWithinShares != EntriesWithinShares || bytesWithinShares != BytesWithinShares)
        {
            throw new InvalidOperationException(InMemoryConstants.Messages.TenantUsageDrifted);
        }
    }

    // Compares the usage too, so it never removes the new one of a tenant that came back.
    private void Forget(string tenant, TenantUsage usage) => _tenants.TryRemove(new KeyValuePair<string, TenantUsage>(tenant, usage));
}
