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
    public async Task RemoveByTagRemovesTaggedEntries()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, VectorAt(SemdisTestingConstants.Cosines.Close), Tagged(SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagShipping));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.ThirdQuestion, VectorAt(SemdisTestingConstants.Cosines.Closest));

        Assert.Equal(2, await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, Token));

        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, Token));
        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.ThirdQuestion, Token)).IsHit);
        Assert.Equal(SemdisTestingConstants.Texts.ThirdQuestion, (await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).Entry?.Question);
    }

    /// <summary>Removing by tag only touches the named scope.</summary>
    [Fact]
    public async Task RemoveByTagIsScopedToOneScope()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope a = ScopeFor();
        CacheScope b = ScopeFor(SemdisTestingConstants.Scopes.TenantB);
        await PutAsync(store, a, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        await PutAsync(store, b, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));

        Assert.Equal(1, await store.RemoveByTagAsync(a, SemdisTestingConstants.Texts.TagRefunds, Token));

        AssertMiss(await store.FindExactAsync(a, SemdisTestingConstants.Texts.Question, Token));
        Assert.True((await store.FindExactAsync(b, SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>Tags are compared exactly: a tag with different letter case does not match.</summary>
    [Fact]
    public async Task TagsAreCaseSensitive()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));

        Assert.Equal(0, await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefundsUpper, Token));
        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
    }

    /// <summary>Storing the same question again replaces its tags, also with none: an old tag no longer removes it and a new one does.</summary>
    [Fact]
    public async Task ReplacingAnEntryReplacesItsTags()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagShipping));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        await PutAsync(store, scope, SemdisTestingConstants.Texts.SecondQuestion, Axis());

        Assert.Equal(0, await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, Token));
        Assert.Equal(1, await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagShipping, Token));
    }

    /// <summary>A tag listed twice is stored once.</summary>
    [Fact]
    public async Task DuplicateTagsAreCollapsed()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();

        CacheEntry entry = await PutAsync(store, ScopeFor(), SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds, SemdisTestingConstants.Texts.TagRefunds));

        Assert.Equal([SemdisTestingConstants.Texts.TagRefunds], entry.Tags);
    }

    /// <summary>Removing by a tag that no entry has removes nothing, and still changes the scope version so a late write with that tag is caught.</summary>
    [Fact]
    public async Task RemoveByUnknownTagRemovesNothing()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        long before = await store.GetScopeVersionAsync(scope, Token);

        Assert.Equal(0, await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagUnknown, Token));

        Assert.True((await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).IsHit);
        Assert.NotEqual(before, await store.GetScopeVersionAsync(scope, Token));
    }

    /// <summary>Removing by tag changes the scope version, so a late write cannot bring the data back.</summary>
    [Fact]
    public async Task RemoveByTagRejectsLateWrites()
    {
        RequireCapability(StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoTags);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged(SemdisTestingConstants.Texts.TagRefunds));
        var late = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };
        await store.RemoveByTagAsync(scope, SemdisTestingConstants.Texts.TagRefunds, Token);

        StoreResult result = await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, new CachedResponse(SemdisTestingConstants.Texts.Answer), Axis(), late, cancellationToken: Token);

        Assert.Equal(StoreStatus.RejectedStaleScope, result.Status);
    }

    /// <summary>Removing an entry by id succeeds once, then reports that it is gone, and lookups no longer find it.</summary>
    [Fact]
    public async Task RemoveEntryByIdRemovesIt()
    {
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        CacheEntry entry = await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());

        Assert.True(await store.RemoveAsync(scope, entry.Id, Token));
        Assert.False(await store.RemoveAsync(scope, entry.Id, Token));

        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
        AssertMiss(await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token));
    }

    /// <summary>Removing an id that was never stored returns false.</summary>
    [Fact]
    public async Task RemoveUnknownIdReturnsFalse()
    {
        ISemdisStore store = CreateStore();

        Assert.False(await store.RemoveAsync(ScopeFor(), Guid.NewGuid(), Token));
    }
}
