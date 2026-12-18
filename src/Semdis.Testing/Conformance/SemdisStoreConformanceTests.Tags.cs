using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    private static CacheEntryOptions Tagged(params string[] tags) => new() { Tags = tags };

    /// <summary>Removing by tag deletes every entry of the scope that carries it and keeps the rest.</summary>
    [Fact]
    public void RemoveByTagRemovesTaggedEntries()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        Put(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close), Tagged(SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagShipping));
        Put(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));

        Assert.Equal(2, store.RemoveByTag(scope, SemdisTestingConstants.Texts.TagRefunds));

        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.Question));
        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.SecondQuestion));
        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.ThirdQuestion).IsHit);
        Assert.Equal(SemdisTestingConstants.Texts.ThirdQuestion, store.FindSimilar(scope, Axis()).Entry?.Question);
    }

    /// <summary>Removing by tag only touches the named scope.</summary>
    [Fact]
    public void RemoveByTagIsScopedToOneScope()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope a = ScopeFor(SemdisTestingConstants.Scopes.TenantA);
        CacheScope b = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        Put(store, a, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        Put(store, b, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));

        Assert.Equal(1, store.RemoveByTag(a, SemdisTestingConstants.Texts.TagRefunds));

        AssertMiss(store.FindExact(a, SemdisTestingConstants.Texts.Question));
        Assert.True(store.FindExact(b, SemdisTestingConstants.Texts.Question).IsHit);
    }

    /// <summary>Tags are compared exactly: a tag with different letter case does not match.</summary>
    [Fact]
    public void TagsAreCaseSensitive()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));

        Assert.Equal(0, store.RemoveByTag(scope, SemdisTestingConstants.Texts.TagRefundsUpper));
        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
    }

    /// <summary>A tag listed twice is stored once.</summary>
    [Fact]
    public void DuplicateTagsAreCollapsed()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();

        CacheEntry entry = Put(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagRefunds));

        Assert.Equal([SemdisTestingConstants.Texts.TagRefunds], entry.Tags);
    }

    /// <summary>Removing by a tag that no entry has removes nothing, and still changes the scope version so a late write with that tag is caught.</summary>
    [Fact]
    public void RemoveByUnknownTagRemovesNothing()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        long before = store.GetScopeVersion(scope);

        Assert.Equal(0, store.RemoveByTag(scope, SemdisTestingConstants.Texts.TagUnknown));

        Assert.True(store.FindExact(scope, SemdisTestingConstants.Texts.Question).IsHit);
        Assert.NotEqual(before, store.GetScopeVersion(scope));
    }

    /// <summary>Removing by tag changes the scope version, so a late write cannot bring the data back.</summary>
    [Fact]
    public void RemoveByTagRejectsLateWrites()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        Put(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        var late = new CacheEntryOptions { ExpectedScopeVersion = store.GetScopeVersion(scope) };
        store.RemoveByTag(scope, SemdisTestingConstants.Texts.TagRefunds);

        StoreResult result = store.TryStore(scope, SemdisTestingConstants.Texts.SecondQuestion, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), late);

        Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
    }

    /// <summary>Removing an entry by id succeeds once, then reports that it is gone, and lookups no longer find it.</summary>
    [Fact]
    public void RemoveEntryByIdRemovesIt()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = Put(store, scope, SemdisTestingConstants.Texts.Question, Axis());

        Assert.True(store.Remove(entry.Id));
        Assert.False(store.Remove(entry.Id));

        AssertMiss(store.FindExact(scope, SemdisTestingConstants.Texts.Question));
        AssertMiss(store.FindSimilar(scope, Axis()));
    }

    /// <summary>Removing an id that was never stored returns false.</summary>
    [Fact]
    public void RemoveUnknownIdReturnsFalse()
    {
        ISemdisStore store = CreateStore();

        Assert.False(store.Remove(Guid.NewGuid()));
    }
}
