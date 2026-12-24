using System.Globalization;
using System.Text.Json;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Testing.Constants;

namespace Semdis.Testing.Conformance;

public abstract partial class SemdisStoreConformanceTests
{
    // Every part of a source, with text and numbers that a careless store changes.
    private static CachedSource[] FullSources()
    {
        using JsonDocument metadata = JsonDocument.Parse(SemdisTestingConstants.Texts.SourceMetadata);
        return
        [
            new CachedSource(SemdisTestingConstants.Texts.SecondSourceId)
            {
                Uri = SemdisTestingConstants.Texts.SourceUri,
                Title = SemdisTestingConstants.Texts.SourceTitle,
                Version = SemdisTestingConstants.Texts.SourceVersion,
                Passage = SemdisTestingConstants.Texts.SourcePassage,
                Citations = [new CachedSourceSpan(0, 3), new CachedSourceSpan(5, 8)],
                Metadata = metadata.RootElement.EnumerateObject().ToDictionary(field => field.Name, field => field.Value, StringComparer.Ordinal),
            },
            new CachedSource(SemdisTestingConstants.Texts.SourceId),
            new CachedSource(SemdisTestingConstants.Texts.SourceId) { Passage = string.Empty },
        ];
    }

    /// <summary>Both lookups return the sources of an answer as they were stored: every part, in order, with exact text and numbers.</summary>
    [Fact]
    public async Task HitReturnsTheSourcesAsStored()
    {
        RequireCapability(StoreCapabilities.Sources, SemdisTestingConstants.Skips.NoSources);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        var response = new CachedResponse(SemdisTestingConstants.Texts.Answer, FullSources());
        CacheEntry stored = await store.StoreAsync(scope, SemdisTestingConstants.Texts.Question, response, Axis(), cancellationToken: Token);
        var versioned = new CacheEntryOptions { ExpectedScopeVersion = await store.GetScopeVersionAsync(scope, Token) };
        await store.TryStoreAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, response, VectorAt(0f), versioned, Token);

        CacheEntry?[] entries =
        [
            stored,
            (await store.FindExactAsync(scope, SemdisTestingConstants.Texts.SecondQuestion, Token)).Entry,
            (await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token)).Entry,
            (await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token)).Entry,
        ];

        Assert.All(entries, entry =>
        {
            Assert.Equal(SemdisTestingConstants.Texts.Answer, entry?.Response.Text);
            AssertSameSources(response.Sources, entry!.Response.Sources);
        });
    }

    private static void AssertSameSources(IReadOnlyList<CachedSource> expected, IReadOnlyList<CachedSource> actual)
    {
        Assert.Equal(expected.Count, actual.Count);
        foreach ((CachedSource wanted, CachedSource found) in expected.Zip(actual))
        {
            Assert.Equal(wanted.Id, found.Id);
            Assert.Equal(wanted.Uri, found.Uri);
            Assert.Equal(wanted.Title, found.Title);
            Assert.Equal(wanted.Version, found.Version);
            Assert.Equal(wanted.Passage, found.Passage);
            Assert.Equal(wanted.Citations, found.Citations);
            Assert.Equal(wanted.Metadata.ToDictionary(field => field.Key, field => field.Value.GetRawText(), StringComparer.Ordinal), found.Metadata.ToDictionary(field => field.Key, field => field.Value.GetRawText(), StringComparer.Ordinal));
        }
    }

    /// <summary>A list of sources without an answer is stored and found like an answer.</summary>
    [Fact]
    public async Task ListOfSourcesWithoutAnAnswerIsFound()
    {
        RequireCapability(StoreCapabilities.Sources, SemdisTestingConstants.Skips.NoSources);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await store.StoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse([new CachedSource(SemdisTestingConstants.Texts.SourceId)]), Axis(), cancellationToken: Token);

        CacheLookupResult found = await store.FindSimilarAsync(scope, Axis(), cancellationToken: Token);

        Assert.False(found.Entry?.Response.HasAnswer);
        Assert.Equal(SemdisTestingConstants.Texts.SourceId, Assert.Single(found.Entry!.Response.Sources).Id);
    }

    /// <summary>An answer that replaces another one has its own sources only, also when it has none.</summary>
    [Fact]
    public async Task ReplacingAnEntryReplacesItsSources()
    {
        RequireCapability(StoreCapabilities.Sources, SemdisTestingConstants.Skips.NoSources);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        await store.StoreAsync(scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.Answer, FullSources()), Axis(), cancellationToken: Token);

        await store.StoreAsync(
            scope, SemdisTestingConstants.Texts.Question, new CachedResponse(SemdisTestingConstants.Texts.SecondAnswer, [new CachedSource(SemdisTestingConstants.Texts.SourceId)]), Axis(), cancellationToken: Token);
        CacheLookupResult second = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis());
        CacheLookupResult third = await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token);

        Assert.Equal(SemdisTestingConstants.Texts.SecondAnswer, second.Entry?.Response.Text);
        Assert.Equal(SemdisTestingConstants.Texts.SourceId, Assert.Single(second.Entry!.Response.Sources).Id);
        Assert.Equal(SemdisTestingConstants.Texts.Answer, third.Entry?.Response.Text);
        Assert.Empty(third.Entry!.Response.Sources);
    }

    /// <summary>An entry takes a tag for each of the most sources it may have, beside all of its own tags, and each of them removes it.</summary>
    [Fact]
    public async Task TagsOfSourcesDoNotUseUpTheTagsOfTheCaller()
    {
        RequireCapability(StoreCapabilities.Sources | StoreCapabilities.Tags, SemdisTestingConstants.Skips.NoSources);
        ISemdisStore store = CreateStore();
        CacheScope scope = ScopeFor();
        string[] own = [.. Enumerable.Range(0, CacheEntryOptions.MaxTags).Select(i => SemdisTestingConstants.Texts.TagRefunds + i.ToString(CultureInfo.InvariantCulture))];
        string[] ofSources = [.. Enumerable.Range(0, CacheEntryOptions.MaxSources).Select(i => new CachedSource(SemdisTestingConstants.Texts.SourceId + i.ToString(CultureInfo.InvariantCulture)).RemovalTag)];
        await PutAsync(store, scope, SemdisTestingConstants.Texts.Question, Axis(), Tagged([.. own, .. ofSources]));

        Assert.Equal(1, await store.RemoveByTagAsync(scope, ofSources[^1], Token));

        AssertMiss(await store.FindExactAsync(scope, SemdisTestingConstants.Texts.Question, Token));
    }
}
