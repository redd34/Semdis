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
        { "metadata without a value", () => new CachedSource("a") { Metadata = new Dictionary<string, JsonElement> { ["page"] = default } } },
    };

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
