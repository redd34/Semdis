using System.Diagnostics;
using Npgsql;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Storage.PostgreSql.Tests;

/// <summary>The removal of a tenant, and the columns for tenants and usage: a table made before there were any, and writers that race a removal.</summary>
public sealed partial class PgVectorStoreTests
{
    private static readonly CachedResponse s_withUsage = new CachedResponse("with usage").WithUsage(new TokenUsage { InputTokens = 7, OutputTokens = 3 });

    // As a version before the columns made it, with one entry of a tenant in it.
    private async Task<string> TableWithoutTenantsAsync()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        await Open(schema, keepSources: false).StoreAsync(s_scope, "old", s_answer, Axis(), cancellationToken: Ct);
        await ExecuteAsync(database.DataSource, $"ALTER TABLE \"{schema}\".\"semdis_test\" DROP COLUMN tenant, DROP COLUMN usage");
        return schema;
    }

    // Stores and finds the question until the answer comes back with its usage, which needs the column.
    private static async Task WaitForUsageAsync(ISemdisStore store)
    {
        var waited = Stopwatch.StartNew();
        do
        {
            Assert.True(waited.Elapsed < TimeSpan.FromSeconds(20), "The store did not start to use the columns.");
            await Task.Delay(20, Ct);
            await store.StoreAsync(s_scope, Question, s_withUsage, Axis(), cancellationToken: Ct);
        }
        while ((await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response.Usage is null);
    }

    [Fact]
    public async Task OldTable_GetsTheTenantColumnsInTheBackground_AndTheFirstRemovalTakesRowsOfUnknownOwner()
    {
        string schema = await TableWithoutTenantsAsync();
        ISemdisStore store = Open(schema, keepSources: false);
        await WaitForUsageAsync(store);
        Assert.True((await store.FindExactAsync(s_scope, "old", Ct)).IsHit);

        // Nobody can tell whose the old row is, so the removal of another tenant takes it, and leaves the row with a known owner.
        Assert.Equal(1, await store.RemoveTenantAsync("fabrikam", Ct));

        Assert.False((await store.FindExactAsync(s_scope, "old", Ct)).IsHit);
        Assert.True((await store.FindExactAsync(s_scope, Question, Ct)).IsHit);
    }

    [Fact]
    public async Task OldTableInUse_HoldsUpNoRequest_AndRefusesTheRemovalUntilTheColumnsAreThere()
    {
        string schema = await TableWithoutTenantsAsync();
        ISemdisStore store = Open(schema, keepSources: false);
        await using (NpgsqlConnection busy = await database.DataSource.OpenConnectionAsync(Ct))
        {
            await using NpgsqlTransaction dump = await busy.BeginTransactionAsync(Ct);
            await using var read = new NpgsqlCommand($"SELECT count(*) FROM \"{schema}\".\"semdis_test\"", busy, dump);
            await read.ExecuteScalarAsync(Ct);

            Task<int> removal = Task.Run(async () => await store.RemoveTenantAsync("contoso", Ct), Ct);
            int lookups = 0;
            while (!removal.IsCompleted)
            {
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(Ct);
                limit.CancelAfter(TimeSpan.FromSeconds(2));
                Assert.True((await store.FindExactAsync(s_scope, "old", limit.Token)).IsHit);
                lookups++;
            }

            await Assert.ThrowsAsync<InvalidOperationException>(async () => await removal);
            Assert.True(lookups > 100, $"Only {lookups} lookups ran while the store tried to add the columns.");
        }

        Assert.Equal(1, await store.RemoveTenantAsync("contoso", Ct));
    }

    [Fact]
    public async Task OldTable_WithoutCreateSchema_RefusesTheRemoval_AndNoticesColumnsThatAreAddedLater()
    {
        string schema = await TableWithoutTenantsAsync();
        ISemdisStore store = Open(schema, keepSources: false, createSchema: false);

        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(async () => await store.RemoveTenantAsync("contoso", Ct));

        string statement = $"ALTER TABLE \"{schema}\".\"semdis_test\" ADD COLUMN IF NOT EXISTS tenant text, ADD COLUMN IF NOT EXISTS usage text";
        Assert.Contains(statement, error.Message, StringComparison.Ordinal);
        Assert.True((await store.FindExactAsync(s_scope, "old", Ct)).IsHit);

        await ExecuteAsync(database.DataSource, statement);
        _clock.Advance(TimeSpan.FromMinutes(1));
        await WaitForUsageAsync(store);
        Assert.Equal(2, await store.RemoveTenantAsync("contoso", Ct));
    }

    // What an older version of the application does: it replaces the answer and its id, and leaves the column it does not know.
    [Fact]
    public async Task AnswerReplacedByAnOlderVersion_DoesNotGetTheUsageOfTheOldAnswer()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Open(schema, keepSources: false);
        await store.StoreAsync(s_scope, Question, s_withUsage, Axis(), cancellationToken: Ct);
        Assert.NotNull((await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response.Usage);

        await ExecuteAsync(database.DataSource, $"UPDATE \"{schema}\".\"semdis_test\" SET id = gen_random_uuid(), response = 'newer'");

        CachedResponse found = (await store.FindExactAsync(s_scope, Question, Ct)).Entry!.Response;
        Assert.Equal("newer", found.Text);
        Assert.Null(found.Usage);
    }

    [Fact]
    public async Task LateWrites_RacingRemovalsOfTheirTenantOnManyConnections_NeverSurvive()
    {
        database.RequireDatabase();
        const int writers = 24;
        ISemdisStore store = Open(database.NewSchema(), keepSources: false);
        CacheScope[] scopes = [s_scope, ScopeFor("contoso", revision: "kb-2")];
        CacheScope other = ScopeFor("fabrikam");
        await store.StoreAsync(other, Question, s_answer, Axis(), cancellationToken: Ct);
        int stored = 0;
        for (int round = 0; round < 30; round++)
        {
            long[] versions = [await store.GetScopeVersionAsync(scopes[0], Ct), await store.GetScopeVersionAsync(scopes[1], Ct)];
            using var start = new SemaphoreSlim(0);
            Task<StoreResult>[] writes = [.. Enumerable.Range(0, writers).Select(writer => Task.Run(
                async () =>
                {
                    await start.WaitAsync(Ct);
                    return await store.TryStoreAsync(scopes[writer % 2], Question + writer, s_answer, Axis(), new CacheEntryOptions { ExpectedScopeVersion = versions[writer % 2] }, Ct);
                },
                Ct))];
            Task<int>[] removals = [.. Enumerable.Range(0, 2).Select(_ => Task.Run(
                async () =>
                {
                    await start.WaitAsync(Ct);
                    return await store.RemoveTenantAsync("contoso", Ct);
                },
                Ct))];

            start.Release(writers + 2);
            int removed = (await Task.WhenAll(removals)).Sum();
            StoreResult[] results = await Task.WhenAll(writes);

            // A write that held the lock before the removal was deleted by it; every later one was rejected.
            Assert.All(results, result => Assert.True(result.IsStored || result.Status == StoreStatus.RejectedStaleScope));
            Assert.Equal(results.Count(result => result.IsStored), removed);
            Assert.Equal(1, (await store.GetStatsAsync(Ct)).EntryCount);
            stored += removed;
        }

        Assert.True(stored > 0, "No write ever came before a removal, so the race was not tested.");
        Assert.True((await store.FindExactAsync(other, Question, Ct)).IsHit);
    }

    [Fact]
    public async Task RemovalOfATenant_InBatches_RacingOtherRemovals_DeletesEachRowOnce_WithoutADeadlock()
    {
        database.RequireDatabase();
        string schema = database.NewSchema();
        ISemdisStore store = Open(schema, keepSources: false);
        CacheScope[] scopes = [s_scope, ScopeFor("contoso", revision: "kb-2"), ScopeFor("fabrikam")];
        const int perScope = 900; // 2,700 rows: more than two batches
        await Parallel.ForEachAsync(
            Enumerable.Range(0, perScope * scopes.Length),
            new ParallelOptions { MaxDegreeOfParallelism = 16, CancellationToken = Ct },
            async (i, ct) => await store.StoreAsync(scopes[i % scopes.Length], Question + i, s_answer, Axis(), new CacheEntryOptions { Tags = ["refunds"] }, ct));

        Task<int>[] work =
        [
            .. Enumerable.Range(0, 3).Select(_ => Task.Run(async () => await Open(schema, keepSources: false).RemoveTenantAsync("contoso", Ct), Ct)),
            Task.Run(async () => await store.RemoveByTagAsync(scopes[0], "refunds", Ct), Ct),
            Task.Run(async () => await store.RemoveScopeAsync(scopes[1], Ct), Ct),
        ];
        int[] deleted = await Task.WhenAll(work);

        Assert.Equal(perScope * 2, deleted.Sum());
        Assert.Equal(perScope, (await store.GetStatsAsync(Ct)).EntryCount);
    }
}
