using System.Buffers.Binary;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Npgsql;
using Semdis.Abstractions.Scoping;
using Semdis.Storage.PostgreSql.Constants;
using Sql = Semdis.Storage.PostgreSql.Constants.PostgreSqlConstants.Sql;

namespace Semdis.Storage.PostgreSql;

public partial class PgVectorStore
{
    private readonly Lock _addTenantsGate = new();
    private volatile bool _hasTenants;
    private Task<Exception?>? _addTenants;
    private long _addTenantsStarted;
    private volatile bool _mayNotAddTenants;

    /// <inheritdoc/>
    /// <remarks>
    /// <para>
    /// <b>It also deletes every entry whose tenant is not known</b>, whoever it belongs to. That is an entry that was stored before the table had a column for
    /// the tenant, or by an application instance that does not write it. So the first call after an upgrade can cost other tenants their older entries.
    /// </para>
    /// <para>
    /// <b>An application instance of a version without this method can still store an answer of the tenant afterwards</b>, because it does not know about the
    /// removal. Upgrade every instance first, and call this again when the last old one has stopped.
    /// </para>
    /// <para>
    /// The call first makes every write that began before it fail its version check, in one short transaction. Then it goes through the table and deletes in
    /// batches, so writers never wait for the whole removal. It returns only when every entry from before the call is gone. When it throws, a part can be gone
    /// and the rest can still be read: call it again.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">The table has no columns for tenants, and the store could not add them. No entry was removed.</exception>
    public async ValueTask<int> RemoveTenantAsync(string tenantId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string tenant = CacheScope.FingerprintOfTenant(tenantId);
        await EnsureSchemaAsync(cancellationToken).ConfigureAwait(false);
        if (!_hasTenants)
        {
            Exception? reason = await AddTenantsAsync(now: true).WaitAsync(cancellationToken).ConfigureAwait(false);
            if (!_hasTenants)
            {
                throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, PostgreSqlConstants.Messages.TenantsMissing, _entriesTable, Format(Sql.AddTenants)), reason);
            }
        }

        // The version is raised after the lock is held, in a statement of its own, so it sees the row of every write that held the lock before
        // and passed its check. A later write reads the new version. So every row to delete has an id up to this one.
        Guid? last = await QueryAsync(
            [(Sql.LockTenant, [Parameter(LockKeyOf(tenant))]), (Format(Sql.RaiseTenant), [Parameter(tenant)])],
            row => row.IsDBNull(0) ? default(Guid?) : row.GetGuid(0),
            default,
            cancellationToken).ConfigureAwait(false);
        int removed = 0;
        Guid after = Guid.Empty;
        while (last is { } end && after != end)
        {
            (Guid? Last, Guid[] Ids) page = await QueryAsync(
                [(Format(Sql.ReadTenantPage), [Parameter(tenant), Parameter(after), Parameter(end), Parameter(PostgreSqlConstants.Limits.TenantPage)])],
                row => (row.IsDBNull(0) ? default(Guid?) : row.GetGuid(0), row.GetFieldValue<Guid[]>(1)),
                default,
                cancellationToken).ConfigureAwait(false);
            if (page.Last is not { } reached)
            {
                break;
            }

            removed += await RemoveEntriesAsync(page.Ids, cancellationToken).ConfigureAwait(false);
            after = reached;
        }

        return removed;
    }

    // Deletes the rows with these ids, and returns once none of them is left. A row that was replaced meanwhile has another id, and stays.
    private async ValueTask<int> RemoveEntriesAsync(Guid[] ids, CancellationToken cancellationToken)
    {
        if (ids.Length == 0)
        {
            return 0;
        }

        int removed = await ExecuteAsync([(Format(Sql.RemoveUnlocked), [Parameter(ids)])], cancellationToken).ConfigureAwait(false);
        if (removed < ids.Length)
        {
            // Some were locked, by a session that deletes or replaces them, or are gone. That session can roll back, so wait for it.
            foreach (Guid id in ids)
            {
                removed += await ExecuteAsync([(Format(Sql.RemoveById), [Parameter(id)])], cancellationToken).ConfigureAwait(false);
            }
        }

        return removed;
    }

    // Starts to look for the columns for tenants and to add them, unless that is going on, or was done less than a while ago and need not be
    // done now. No caller's token stops it, and only a removal waits for it: the store works without the columns, and another application
    // instance or a person can add them later. The task never fails; it returns why the columns are not there.
    private Task<Exception?> AddTenantsAsync(bool now)
    {
        lock (_addTenantsGate)
        {
            if (_addTenants is null || (_addTenants.IsCompleted && (now || _time.GetElapsedTime(_addTenantsStarted) >= PostgreSqlConstants.Limits.TenantsLookInterval)))
            {
                _addTenantsStarted = _time.GetTimestamp();
                bool add = _createSchema && (now || !_mayNotAddTenants);

                // Without the caller's context, or its ambient transaction would hold the lock of ALTER TABLE until the caller ends it.
                using AsyncFlowControl flow = ExecutionContext.SuppressFlow();
                _addTenants = Task.Run(() => TryAddTenantsAsync(add));
            }

            return _addTenants;
        }
    }

    private async Task<Exception?> TryAddTenantsAsync(bool add)
    {
        Exception? reason = null;
        int tries = add ? PostgreSqlConstants.Limits.AddTenantsTries : 0;
        while (true)
        {
            try
            {
                // Also after the last try, which can have added the columns.
                SchemaState state = await ReadSchemaAsync(CancellationToken.None).ConfigureAwait(false);
                if (state.HasTenants)
                {
                    UseColumns(state);
                    return null;
                }

                if (tries-- == 0)
                {
                    return reason;
                }

                await ExecuteAsync([(Sql.GiveWay, []), (Format(Sql.AddTenants), [])], CancellationToken.None).ConfigureAwait(false);
            }
            catch (PostgresException exception) when (exception.SqlState is PostgresErrorCodes.LockNotAvailable)
            {
                reason = exception;
                await Task.Delay(PostgreSqlConstants.Limits.AddTenantsDelay).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // Without the right to change the table, every try would only add an error to the log of the server.
                _mayNotAddTenants = exception is PostgresException { SqlState: PostgresErrorCodes.InsufficientPrivilege };
                return exception;
            }
        }
    }

    // The key of the advisory lock of a tenant of this cache. Two tenants with one key only wait for each other.
    private long LockKeyOf(string tenant) => BinaryPrimitives.ReadInt64LittleEndian(SHA256.HashData(Encoding.UTF8.GetBytes(_versionsTable + tenant)));
}
