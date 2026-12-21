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
    public void ExactLookupNeverCrossesScopes()
    {
        ISemdisStore store = CreateStore();
        Put(store, ScopeFor(SemdisTestingConstants.Scopes.TenantB), SemdisTestingConstants.Texts.Question, Axis());

        AssertMiss(store.FindExact(ScopeFor(SemdisTestingConstants.Scopes.TenantA), SemdisTestingConstants.Texts.Question));
    }

    /// <summary>A closer entry in another tenant is never returned: the lookup returns this tenant's own, farther entry.</summary>
    [Fact]
    public void SemanticLookupNeverCrossesScopes()
    {
        ISemdisStore store = CreateStore();
        CacheScope mine = ScopeFor(SemdisTestingConstants.Scopes.TenantA);
        CacheEntry own = Put(store, mine, SemdisTestingConstants.Texts.Question, VectorAt(SemdisTestingConstants.Cosines.Close));
        Put(store, ScopeFor(SemdisTestingConstants.Scopes.TenantB), SemdisTestingConstants.Texts.SecondQuestion, Axis());

        CacheLookupResult result = store.FindSimilar(mine, Axis());

        Assert.Equal(own.Id, result.Entry?.Id);
        AssertMiss(store.FindSimilar(ScopeFor(SemdisTestingConstants.Scopes.UnknownTenant), Axis()));
    }

    /// <summary>Changing any one scope field (authorization, revision, context, model) moves a lookup to a different, empty partition.</summary>
    [Fact]
    public void EveryScopeFieldIsolatesEntries()
    {
        ISemdisStore store = CreateStore();
        Put(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis());
        CacheScope[] others =
        [
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.OtherAuthorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Cache.Model),
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.OtherRevision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Cache.Model),
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.OtherContext, SemdisTestingConstants.Cache.Model),
            BuildScope(SemdisTestingConstants.Scopes.TenantA, SemdisTestingConstants.Scopes.Authorization, SemdisTestingConstants.Scopes.Revision, SemdisTestingConstants.Scopes.Context, SemdisTestingConstants.Scopes.OtherModel),
        ];

        foreach (CacheScope other in others)
        {
            AssertMiss(store.FindExact(other, SemdisTestingConstants.Texts.Question));
            AssertMiss(store.FindSimilar(other, Axis()));
        }
    }

    /// <summary>Removing a scope deletes its entries, returns how many, and leaves other scopes alone.</summary>
    [Fact]
    public void RemoveScopeOnlyAffectsThatScope()
    {
        ISemdisStore store = CreateStore();
        CacheScope a = ScopeFor(SemdisTestingConstants.Scopes.TenantA);
        CacheScope b = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        Put(store, a, SemdisTestingConstants.Texts.Question, Axis());
        Put(store, a, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close));
        Put(store, b, SemdisTestingConstants.Texts.Question, Axis());

        Assert.Equal(2, store.RemoveScope(a));

        AssertMiss(store.FindExact(a, SemdisTestingConstants.Texts.Question));
        AssertMiss(store.FindSimilar(a, Axis()));
        Assert.True(store.FindExact(b, SemdisTestingConstants.Texts.Question).IsHit);
    }

    /// <summary>Reading a scope version twice, or storing an entry, does not change it.</summary>
    [Fact]
    public void ScopeVersionIsStableUntilInvalidated()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        long before = store.GetScopeVersion(scope);

        Assert.Equal(before, store.GetScopeVersion(scope));
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());

        Assert.Equal(before, store.GetScopeVersion(scope));
    }

    /// <summary>Removing a scope changes its version.</summary>
    [Fact]
    public void RemoveScopeChangesScopeVersion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        long before = store.GetScopeVersion(scope);

        store.RemoveScope(scope);

        Assert.NotEqual(before, store.GetScopeVersion(scope));
    }

    /// <summary>Removing one entry changes the version of its scope.</summary>
    [Fact]
    public void RemoveEntryChangesScopeVersion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        long before = store.GetScopeVersion(scope);

        Assert.True(store.Remove(entry.Id));

        Assert.NotEqual(before, store.GetScopeVersion(scope));
    }

    /// <summary>A write that carries the current version token is stored.</summary>
    [Fact]
    public void WriteWithCurrentVersionIsStored()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions { ExpectedScopeVersion = store.GetScopeVersion(scope) };

        StoreResult result = store.TryStore(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), options);

        Assert.True(result.IsStored);
        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
    }

    /// <summary>A late write, whose scope was invalidated after the token was read, is rejected and stores nothing.</summary>
    [Fact]
    public void LateWriteIsRejectedAfterInvalidation()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions { ExpectedScopeVersion = store.GetScopeVersion(scope) };
        store.RemoveScope(scope);

        StoreResult result = store.TryStore(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), options);

        Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
        Assert.False(result.IsStored);
        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.Question));
        Assert.Equal(0, store.Count);
    }

    /// <summary><c>Store</c> cannot report a stale scope, so it refuses a version token.</summary>
    [Fact]
    public void StoreRefusesVersionToken()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var options = new CacheEntryOptions { ExpectedScopeVersion = store.GetScopeVersion(scope) };

        Assert.ThrowsAny<ArgumentException>(() => Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), options));
    }

    /// <summary>Removing an entry by id through another scope removes nothing, returns false and leaves the owner's version alone.</summary>
    [Fact]
    public void ScopedRemoveNeverCrossesScopes()
    {
        ISemdisStore store = CreateStore();
        CacheScope a = ScopeFor(SemdisTestingConstants.Scopes.TenantA);
        CacheScope b = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        CacheEntry entryB = Put(store, b, SemdisTestingConstants.Texts.Question, Axis());
        long versionB = store.GetScopeVersion(b);

        Assert.False(store.Remove(a, entryB.Id));

        Assert.True(store.FindExact(b, SemdisTestingConstants.Texts.Question).IsHit);
        Assert.Equal(versionB, store.GetScopeVersion(b));
        Assert.Equal(1, store.Count);
    }

    /// <summary>Removing an entry by id through its own scope removes it, returns true once, and changes that scope's version.</summary>
    [Fact]
    public void ScopedRemoveRemovesOwnEntryAndChangesVersion()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        long before = store.GetScopeVersion(scope);

        Assert.True(store.Remove(scope, entry.Id));
        Assert.False(store.Remove(scope, entry.Id));

        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.Question));
        Assert.NotEqual(before, store.GetScopeVersion(scope));
    }
}
