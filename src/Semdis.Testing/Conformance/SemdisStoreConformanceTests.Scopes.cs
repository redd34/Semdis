using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    /// <summary>An identical question stored for another tenant is never returned by an exact lookup.</summary>
    [Fact]
    public async Task ExactLookupNeverCrossesScopes()
    {
        ISemdisStore store = CreateStore();
        await PutAsync(store, ScopeFor(SemdisTestingConstants.Scopes.TenantB), SemdisTestingConstants.Texts.Question, Axis());

        AssertMiss(await store.FindExactAsync(ScopeFor(), SemdisTestingConstants.Texts.Question, Token));
    }

    /// <summary>A closer entry in another tenant is never returned: the lookup returns this tenant's own, farther entry.</summary>
    [Fact]
    public async Task SemanticLookupNeverCrossesScopes()
    {
        ISemdisStore store = CreateStore();
        CacheScope mine = ScopeFor();
        CacheEntry own = await PutAsync(store, mine, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        await PutAsync(store, ScopeFor(SemdisTestingConstants.Scopes.TenantB), SemdisTestingConstants.Texts.SecondQuestion, Axis());

        CacheLookupResult result = await store.FindSimilarAsync(mine, Axis(), cancellationToken: Token);

        Assert.Equal(own.Id, result.Entry?.Id);
        AssertMiss(await store.FindSimilarAsync(ScopeFor(SemdisTestingConstants.Scopes.UnknownTenant), Axis(), cancellationToken: Token));
    }

    /// <summary>Changing any one scope field (authorization, revision, context, model) moves a lookup to a different, empty partition.</summary>
    [Fact]
    public async Task EveryScopeFieldIsolatesEntries()
    {
        ISemdisStore store = CreateStore();
        await PutAsync(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis());
        CacheScope[] others =
        [
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.OtherAuthorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Cache.Model),
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.OtherRevision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Cache.Model),
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.OtherContext, SemdisTestingConstants.Cache.Model),
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Scopes.OtherModel),
        ];

        foreach (CacheScope other in others)
        {
            AssertMiss(await store.FindExactAsync(other, SemdisTestingConstants.Texts.Question, Token));
            AssertMiss(await store.FindSimilarAsync(other, Axis(), cancellationToken: Token));
        }
    }

    /// <summary>Removing a scope deletes its entries, returns how many, and leaves other scopes alone.</summary>
    [Fact]
    public async Task RemoveScopeOnlyAffectsThatScope()
    {
        ISemdisStore store = CreateStore();
        CacheScope a = ScopeFor();
        CacheScope b = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        await PutAsync(store, a, SemdisTestingConstants.Texts.Question, Axis());
        await PutAsync(store, a, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));
        await PutAsync(store, b, SemdisTestingConstants.Texts.Question, Axis());

        Assert.Equal(2, await store.RemoveScopeAsync(a, Token));

        AssertMiss(await store.FindExactAsync(a, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await store.FindSimilarAsync(a, Axis(), cancellationToken: Token));
        Assert.True((await store.FindExactAsync(b, SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>Reading a scope version twice, or storing an entry, does not change it.</summary>
    [Fact]
    public async Task ScopeVersionIsStableUntilInvalidated()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        long before = await store.GetScopeVersionAsync(scope, Token);

        Assert.Equal(before, await store.GetScopeVersionAsync(scope, Token));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());

        Assert.Equal(before, await store.GetScopeVersionAsync(scope, Token));
    }

    /// <summary>Removing a scope changes its version.</summary>
    [Fact]
    public async Task RemoveScopeChangesScopeVersion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        long before = await store.GetScopeVersionAsync(scope, Token);

        await store.RemoveScopeAsync(scope, Token);

        Assert.NotEqual(before, await store.GetScopeVersionAsync(scope, Token));
    }

    /// <summary>Removing one entry changes the version of its scope.</summary>
    [Fact]
    public async Task RemoveEntryChangesScopeVersion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        long before = await store.GetScopeVersionAsync(scope, Token);

        Assert.True(await store.RemoveAsync(scope, entry.Id, Token));

        Assert.NotEqual(before, await store.GetScopeVersionAsync(scope, Token));
    }

    /// <summary>A write that carries the current version token is stored.</summary>
    [Fact]
    public async Task WriteWithCurrentVersionIsStored()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };

        StoreResult result = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), options, cancellationToken: Token);

        Assert.True(result.IsStored);
        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>A late write, whose scope was invalidated after the token was read, is rejected and stores nothing.</summary>
    [Fact]
    public async Task LateWriteIsRejectedAfterInvalidation()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };
        await store.RemoveScopeAsync(scope, Token);

        StoreResult result = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), options, cancellationToken: Token);

        Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
        Assert.False(result.IsStored);
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        Assert.Equal(0, (await store.GetStatsAsync(Token)).EntryCount);
    }

    /// <summary><c>Store</c> cannot report a stale scope, so it refuses a version token.</summary>
    [Fact]
    public async Task StoreRefusesVersionToken()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };

        await Assert.ThrowsAnyAsync<ArgumentException>(async () => await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), options));
    }

    /// <summary>Removing an entry by id through another scope removes nothing, returns false and leaves the owner's version alone.</summary>
    [Fact]
    public async Task ScopedRemoveNeverCrossesScopes()
    {
        ISemdisStore store = CreateStore();
        CacheScope a = ScopeFor();
        CacheScope b = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        CacheEntry entryB = await PutAsync(store, b, SemdisTestingConstants.Texts.Question, Axis());
        long versionB = await store.GetScopeVersionAsync(b, Token);

        Assert.False(await store.RemoveAsync(a, entryB.Id, Token));

        Assert.True((await store.FindExactAsync(b, SemdisTestingConstants.Texts.Question, Token)).IsHit);
        Assert.Equal(versionB, await store.GetScopeVersionAsync(b, Token));
        Assert.Equal(1, (await store.GetStatsAsync(Token)).EntryCount);
    }

    /// <summary>Removing an entry by id through its own scope removes it, returns true once, and changes that scope's version.</summary>
    [Fact]
    public async Task ScopedRemoveRemovesOwnEntryAndChangesVersion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        long before = await store.GetScopeVersionAsync(scope, Token);

        Assert.True(await store.RemoveAsync(scope, entry.Id, Token));
        Assert.False(await store.RemoveAsync(scope, entry.Id, Token));

        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        Assert.NotEqual(before, await store.GetScopeVersionAsync(scope, Token));
    }
}
