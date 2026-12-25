using System.Text.Json;

namespace Semdis.InMemory.Tests;

/// <summary>The source model and its stored form: limits, copies, and what cannot be read back.</summary>
public sealed class CachedSourceTests
{
    private const string Lone = "\ud800";

    public static TheoryData<string, Func<CachedSource>> Refused => new()
    {
        { "blank id", () => new CachedSource("  ") },
        { "long id", () => new CachedSource(new string('i', CachedSource.MaxIdLength + 1)) },
        { "id with half a character", () => new CachedSource("a" + Lone) },
        { "long link", () => new CachedSource("a") { Uri = new string('u', CachedSource.MaxUriLength + 1) } },
        { "long title", () => new CachedSource("a") { Title = new string('t', CachedSource.MaxTitleLength + 1) } },
        { "long version", () => new CachedSource("a") { Version = new string('v', CachedSource.MaxVersionLength + 1) } },
        { "passage with half a character", () => new CachedSource("a") { Passage = Lone } },
        { "citation before the answer", () => new CachedSource("a") { Citations = [new CachedSourceSpan(-1, 2)] } },
        { "citation that ends first", () => new CachedSource("a") { Citations = [new CachedSourceSpan(3, 2)] } },
        { "metadata name with half a character", () => new CachedSource("a") { Metadata = new Dictionary<string, JsonElement> { [Lone] = JsonSerializer.SerializeToElement(1) } } },
        { "metadata nested too deep", () => new CachedSource("a") { Metadata = Page(new string('[', 65) + new string(']', 65)) } },
        { "metadata with half a character", () => new CachedSource("a") { Metadata = Page("\"\\ud800\"") } },
        { "metadata without a value", () => new CachedSource("a") { Metadata = new Dictionary<string, JsonElement> { ["page"] = default } } },
    };

    private static Dictionary<string, JsonElement> Page(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 200 });
        return new() { ["page"] = document.RootElement.Clone() };
    }

    // The parser of the application may allow more than the one that reads the stored text.
    [Theory]
    [InlineData("[1,]", "[1]")]
    [InlineData("{ \"a\": 1.10, /* note */ \"b\": 9007199254740993 }", "{\"a\":1.10,\"b\":9007199254740993}")]
    [InlineData("[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]", null)]
    public void Metadata_that_is_accepted_is_read_back(string json, string? expected)
    {
        var response = new CachedResponse("a", [new CachedSource("a") { Metadata = Page(json) }]);

        Assert.True(CachedResponse.TryRestore("a", response.SerializeSources(), out CachedResponse? read));
        Assert.Equal(expected ?? json, Assert.Single(read.Sources).Metadata["page"].GetRawText());
    }

    [Fact]
    public void Response_can_be_left_without_its_sources_but_not_empty()
    {
        var plain = new CachedResponse("a");

        Assert.Same(plain, plain.WithoutSources());
        Assert.Empty(new CachedResponse("a", [new CachedSource("b")]).WithoutSources().Sources);
        Assert.Throws<CacheEntryRefusedException>(() => new CachedResponse([new CachedSource("b")]).WithoutSources());
    }

    // A store that writes the whole response as JSON could do so before there were sources.
    [Fact]
    public void Json_of_a_plain_response_can_still_be_read() => Assert.Equal("ok", JsonSerializer.Deserialize<CachedResponse>("""{"Text":"ok"}""")!.Text);

    [Fact]
    public void Store_that_keeps_no_sources_drops_them()
    {
        var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, KeepSources = false });

        CacheEntry entry = store.Store(TestData.Scope(), "q", new CachedResponse("a", [new CachedSource("b")]), Vector());

        Assert.Empty(entry.Response.Sources);
        Assert.Throws<CacheEntryRefusedException>(() => store.Store(TestData.Scope(), "q", new CachedResponse([new CachedSource("b")]), Vector()));
    }

    [Fact]
    public void Size_of_sources_does_not_make_the_largest_estimate_negative()
    {
        var store = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = 0.9f, MaxEntryBytes = 1000 }, new InMemoryStoreComponents { SizeEstimator = new LargestEstimator() });

        StoreResult result = store.TryStore(TestData.Scope(), "q", new CachedResponse("a", [new CachedSource("b")]), Vector());

        Assert.Equal((StoreStatus.RejectedTooLarge, long.MaxValue), (result.Status, result.EstimatedBytes));
    }

    private static float[] Vector()
    {
        float[] vector = new float[TestData.Scope().EmbeddingDimensions];
        vector[0] = 1f;
        return vector;
    }

    private sealed class LargestEstimator : ISizeEstimator
    {
        public long Estimate(string question, string canonicalKey, string response, int dimensions, string[] tags, bool hasExpiry) => long.MaxValue;
    }

    [Theory]
    [MemberData(nameof(Refused))]
    public void Source_that_cannot_be_kept_is_refused(string name, Func<CachedSource> create)
    {
        Assert.NotEmpty(name);
        Assert.ThrowsAny<ArgumentException>(create);
    }

    [Fact]
    public void Parts_are_accepted_up_to_their_longest()
    {
        var source = new CachedSource(new string('i', CachedSource.MaxIdLength))
        {
            Uri = new string('u', CachedSource.MaxUriLength),
            Title = new string('t', CachedSource.MaxTitleLength),
            Version = new string('v', CachedSource.MaxVersionLength),
            Citations = [new CachedSourceSpan(4, 4)], // a mark at a place, without text
        };

        Assert.True(CachedResponse.TryRestore("a", new CachedResponse("a", [source]).SerializeSources(), out CachedResponse? read));
        Assert.Equal(source.Title, Assert.Single(read.Sources).Title);
    }

    [Fact]
    public void Metadata_outlives_the_document_it_was_parsed_from()
    {
        CachedSource source;
        using (JsonDocument document = JsonDocument.Parse("""{"page":{"from":4}}"""))
        {
            source = new CachedSource("a") { Metadata = new Dictionary<string, JsonElement> { ["page"] = document.RootElement.GetProperty("page") } };
        }

        Assert.Equal(4, source.Metadata["page"].GetProperty("from").GetInt32());
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"s":[{"id":"a"}]}""")]
    [InlineData("""{"v":2,"s":[{"id":"a"}]}""")]
    [InlineData("""{"v":1}""")]
    [InlineData("""{"v":1,"s":[]}""")]
    [InlineData("""{"v":1,"s":[{"title":"no id"}]}""")]
    [InlineData("""{"v":1,"s":[{"id":7}]}""")]
    [InlineData("""{"v":1,"s":[{"id":"a","at":[1]}]}""")]
    public void Stored_sources_that_cannot_be_read_do_not_give_a_response(string stored)
    {
        Assert.False(CachedResponse.TryRestore("answer", stored, out CachedResponse? response));
        Assert.Null(response);
    }

    [Fact]
    public void Response_needs_an_answer_or_a_source()
    {
        Assert.Throws<ArgumentException>(() => new CachedResponse(Array.Empty<CachedSource>()));
        Assert.Throws<ArgumentNullException>(() => new CachedResponse("a", [null!]));
        Assert.Null(new CachedResponse("a").SerializeSources());
    }

    [Fact]
    public void Removal_tag_is_a_hash_that_differs_for_each_id()
    {
        string tag = new CachedSource("Kb/1").RemovalTag;

        Assert.Equal(tag, new CachedSource("Kb/1") { Title = "other" }.RemovalTag);
        Assert.NotEqual(tag, new CachedSource("kb/1").RemovalTag);
        Assert.DoesNotContain("Kb/1", tag, StringComparison.Ordinal);
    }
}
