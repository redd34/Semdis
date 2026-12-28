using System.Globalization;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    /// <summary>Removing a tenant deletes the entries of all its scopes, returns how many, and leaves the other tenants and their versions alone.</summary>
    [Fact]
    public async Task RemoveTenantRemovesEveryScopeOfThatTenantOnly()
    {
        RequireCapability(StoreCapabilities.TenantRemoval, SemdisTestingConstants.Skips.NoTenantRemoval);
        ISemdisStore store = CreateStore();
        CacheScope[] erased = [ScopeFor(), RevisionScope(SemdisTestingConstants.Scopes.OtherRevision)];
        CacheScope other = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        await PutAsync(store, erased[0], SemdisTestingConstants.Texts.Question, Axis());
        await PutAsync(store, erased[0], SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));
        await PutAsync(store, erased[1], SemdisTestingConstants.Texts.Question, Axis());
        CacheEntry kept = await PutAsync(store, other, SemdisTestingConstants.Texts.Question, Axis());
        long otherVersion = await store.GetScopeVersionAsync(other, Token);

        Assert.Equal(0, await store.RemoveTenantAsync(SemdisTestingConstants.Scopes.UnknownTenant, Token));
        Assert.Equal(3, await store.RemoveTenantAsync(SemdisTestingConstants.Scopes.TenantA, Token));

        foreach (CacheScope scope in erased)
        {
            AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
            AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
        }

        Assert.Equal(kept.Id, (await store.FindExactAsync(other, SemdisTestingConstants.Texts.Question, Token)).Entry?.Id);
        Assert.Equal(otherVersion, await store.GetScopeVersionAsync(other, Token));
        Assert.Equal(1, (await store.GetStatsAsync(Token)).EntryCount);

        // The tenant can go on using the cache, also after a cleanup.
        await PutAsync(store, erased[0], SemdisTestingConstants.Texts.Question, Axis());
        await store.CompactAsync(Token);
        Assert.True((await store.FindExactAsync(erased[0], SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>A late write, whose tenant was removed after the token was read, is rejected and stores nothing, also in a scope that held no entries.</summary>
    [Fact]
    public async Task LateWriteIsRejectedAfterTenantRemoval()
    {
        RequireCapability(StoreCapabilities.TenantRemoval, SemdisTestingConstants.Skips.NoTenantRemoval);
        ISemdisStore store = CreateStore();
        CacheScope[] scopes = [ScopeFor(), RevisionScope(SemdisTestingConstants.Scopes.OtherRevision)];
        await PutAsync(store, scopes[0], SemdisTestingConstants.Texts.SecondQuestion, Axis());
        CacheEntryOptions[] stale = await ExpectCurrentVersionsAsync(store, scopes);

        await store.RemoveTenantAsync(SemdisTestingConstants.Scopes.TenantA, Token);

        for (int i = 0; i < scopes.Length; i++)
        {
            StoreResult result = await store.TryStoreAsync(scopes[i], SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), stale[i], Token);

            Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
            AssertMiss(await store.FindExactAsync(scopes[i], SemdisTestingConstants.Texts.Question, Token));
        }

        Assert.Equal(0, (await store.GetStatsAsync(Token)).EntryCount);
    }

    /// <summary>
    /// Stress test, bounded and fast: like <see cref="LateWritesNeverSurviveConcurrentInvalidation"/>, but the writes go to two scopes of a tenant
    /// that is removed meanwhile. One scope is new in every round, because a store can treat a scope that it does not know yet differently.
    /// An entry of another tenant must stay.
    /// </summary>
    [Fact]
    public async Task LateWritesNeverSurviveConcurrentTenantRemoval()
    {
        RequireCapability(StoreCapabilities.TenantRemoval, SemdisTestingConstants.Skips.NoTenantRemoval);
        const int half = SemdisTestingConstants.Limits.StressWriters / 2;
        ISemdisStore store = CreateStore();
        CacheScope other = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        await PutAsync(store, other, SemdisTestingConstants.Texts.Question, Axis());
        var response = new CachedResponse(SemdisTestingConstants.Texts.Answer);
        for (int round = 0; round < SemdisTestingConstants.Limits.StressRounds; round++)
        {
            CacheScope[] scopes = [ScopeFor(), RevisionScope(round.ToString(CultureInfo.InvariantCulture))];
            CacheEntryOptions[] stale = await ExpectCurrentVersionsAsync(store, scopes);
            Task<StoreResult> Write(int writer) => store.TryStoreAsync(scopes[writer % 2], SemdisTestingConstants.Texts.Question + writer, response, Axis(), stale[writer % 2], Token).AsTask();

            List<Task<StoreResult>> writes = [.. Enumerable.Range(0, half).Select(Write)];
            Task<int> removal = Task.Run(async () => await store.RemoveTenantAsync(SemdisTestingConstants.Scopes.TenantA, Token), Token);
            writes.AddRange(Enumerable.Range(half, half).Select(Write));
            await removal;
            writes.AddRange(Enumerable.Range(SemdisTestingConstants.Limits.StressWriters, 2).Select(Write));
            StoreResult[] results = await Task.WhenAll(writes);

            Assert.All(results, result => Assert.True(result.IsStored || result.Status == StoreStatus.RejectedStaleScope));
            for (int writer = 0; writer < writes.Count; writer++)
            {
                AssertMiss(await store.FindExactAsync(scopes[writer % 2], SemdisTestingConstants.Texts.Question + writer, Token));
            }
        }

        Assert.True((await store.FindExactAsync(other, SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>A store that does not report <see cref="StoreCapabilities.TenantRemoval"/> refuses the call. A count of <c>0</c> would look like success.</summary>
    [Fact]
    public async Task StoreWithoutTenantRemovalRefusesIt()
    {
        RequireMissingCapability(StoreCapabilities.TenantRemoval, SemdisTestingConstants.Skips.HasTenantRemoval);
        ISemdisStore store = CreateStore();

        await Assert.ThrowsAnyAsync<NotSupportedException>(async () => await store.RemoveTenantAsync(SemdisTestingConstants.Scopes.TenantA, Token));
    }

    // Another scope of the first tenant.
    private static CacheScope RevisionScope(string revision)
        => BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, revision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Cache.Model);

    private static async Task<CacheEntryOptions[]> ExpectCurrentVersionsAsync(ISemdisStore store, CacheScope[] scopes)
    {
        var options = new CacheEntryOptions[scopes.Length];
        for (int i = 0; i < scopes.Length; i++)
        {
            options[i] = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scopes[i], Token) };
        }

        return options;
    }
}
