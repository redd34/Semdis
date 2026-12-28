using System.Globalization;
using Semdis.Abstractions.Constants;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Abstractions.Stores;

public abstract partial class SemdisStoreBase
{
    /// <summary>
    /// Gets a value indicating whether the provider keeps <see cref="StoreRecord.Tenant"/> and <see cref="StoreRecord.Details"/> of every record and
    /// returns them also from a listing without content. Only then can a tenant be removed, and only then does a hit know what its answer cost.
    /// A provider that returns <see langword="true"/> also reports <see cref="StoreCapabilities.TenantRemoval"/> from its factory.
    /// </summary>
    protected virtual bool KeepsTenants => false;

    /// <inheritdoc/>
    /// <remarks>
    /// Every entry from before is hidden in one step, by one write of the tenant's own state, and is deleted after that. So when the call throws after that
    /// step, nothing of the tenant can be read, and a second call or <see cref="CompactAsync"/> deletes the rest. It reads the whole cache, without the
    /// content. A record without a <see cref="StoreRecord.Tenant"/> can belong to anyone, so it is deleted too.
    /// </remarks>
    public async ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string tenant = CacheScope.FingerprintOfTenant(tenantId);
        if (!KeepsTenants)
        {
            throw new NotSupportedException(string.Format(CultureInfo.InvariantCulture, AbstractionsConstants.Messages.TenantRemovalNotSupported, GetType().Name));
        }

        await EnsureInitializedAsync(cancellationToken).ConfigureAwait(false);
        Commit? commit = await CommitAsync(tenant, tag: null, entryId: null, cancellationToken).ConfigureAwait(false);
        int removed = 0;
        var targeted = new List<StoreRecord>();
        await foreach (StoreRecord record in ListRecordsAsync(scope: null, withContent: false, cancellationToken).ConfigureAwait(false))
        {
            if (record.Tenant is null
                || (string.Equals(record.Tenant, tenant, StringComparison.Ordinal) && RecordDetails.Read(record).TenantVersion < commit!.Version))
            {
                removed++;
                await CollectAsync(targeted, record, cancellationToken).ConfigureAwait(false);
            }
        }

        if (targeted.Count > 0)
        {
            await DeleteRecordsAsync(targeted, cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }

    // The states that decide over the entries of a scope: its own and that of its tenant, read at once. Without KeepsTenants no
    // tenant can be removed, so the second is not read.
    private async ValueTask<(StoreScopeState? Scope, StoreScopeState? Tenant)> ReadStatesAsync(CacheScope scope, CancellationToken cancellationToken)
    {
        if (!KeepsTenants)
        {
            return (await ReadStateAsync(scope.Fingerprint, cancellationToken).ConfigureAwait(false), null);
        }

        Task<StoreScopeState?> ofScope = ReadStateAsync(scope.Fingerprint, cancellationToken).AsTask();
        Task<StoreScopeState?> ofTenant = ReadStateAsync(CacheScope.FingerprintOfTenant(scope.TenantId), cancellationToken).AsTask();
        await Task.WhenAll(ofScope, ofTenant).ConfigureAwait(false);
        return (await ofScope.ConfigureAwait(false), await ofTenant.ConfigureAwait(false));
    }

    // Whether no removal of the tenant came after the record was written. The state of a tenant has a floor and never a mark.
    private static bool ShowsTenant(Ledger tenant, StoreRecord record) => RecordDetails.Read(record).TenantVersion >= tenant.Floor;

    // What the base keeps in StoreRecord.Details: a format number, the version of the tenant the writer read, and the usage.
    private readonly record struct RecordDetails(long TenantVersion, TokenUsage? Usage)
    {
        // What cannot be read counts as written before every removal, so it can only hide more, and as an answer without a known cost.
        public static RecordDetails Read(StoreRecord record)
        {
            // Parts after the third are ignored, so a later version can add one.
            string[] parts = record.Details?.Split(AbstractionsConstants.Store.DetailsSeparator) ?? [];
            return parts.Length >= 3
                && string.Equals(parts[0], AbstractionsConstants.Store.DetailsFormat, StringComparison.Ordinal)
                && long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long version)
                ? new RecordDetails(version, TokenUsage.Deserialize(parts[2]))
                : default;
        }

        // Null when there is nothing to say, which is most records.
        public string? Write() => TenantVersion == 0 && Usage is null
            ? null
            : string.Create(CultureInfo.InvariantCulture, $"{AbstractionsConstants.Store.DetailsFormat}{AbstractionsConstants.Store.DetailsSeparator}{TenantVersion}{AbstractionsConstants.Store.DetailsSeparator}{Usage?.Serialize()}");
    }
}
