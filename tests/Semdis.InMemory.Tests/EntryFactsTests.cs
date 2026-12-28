using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

/// <summary>What an entry says about itself beside its answer: the tokens the answer cost and when it was stored.</summary>
public sealed class EntryFactsTests
{
    private static readonly TokenUsage s_usage = new() { InputTokens = 812, OutputTokens = 96 };

    [Theory]
    [InlineData(812L, 96L)]
    [InlineData(null, 96L)]
    [InlineData(0L, null)]
    [InlineData(null, null)]
    [InlineData(long.MaxValue, long.MaxValue)]
    public void Usage_Reads_Back_What_It_Wrote(long? input, long? output)
    {
        var usage = new TokenUsage { InputTokens = input, OutputTokens = output };

        Assert.Equal(usage, TokenUsage.Deserialize(usage.Serialize()));
        Assert.Equal(usage, TokenUsage.Deserialize(usage.Serialize() + ",908")); // a number that a later version added
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("812")]
    [InlineData("812,x")]
    [InlineData("-1,96")]
    [InlineData("9223372036854775808,1")]
    public void Unreadable_Usage_Is_No_Usage(string? text) => Assert.Null(TokenUsage.Deserialize(text));

    [Fact]
    public void Response_Keeps_Its_Usage_And_Sources_When_The_Other_Changes()
    {
        CachedResponse plain = new("answer", [new CachedSource("a")]);

        CachedResponse priced = plain.WithUsage(s_usage);

        Assert.Null(plain.Usage);
        Assert.Equal((s_usage, "answer", 1), (priced.Usage, priced.Text, priced.Sources.Count));
        Assert.Same(priced, priced.WithUsage(s_usage with { }));
        Assert.Equal(s_usage, priced.WithoutSources().Usage);
        Assert.Null(priced.WithUsage(null).Usage);
    }

    [Fact]
    public void Hit_Says_What_The_Answer_Cost_And_When_It_Was_Stored()
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 28, 9, 30, 15, 250, TimeSpan.Zero));
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, TimeProvider = time });
        CacheScope scope = TestData.Scope();
        DateTimeOffset storedAt = time.GetUtcNow();
        CacheEntry plain = cache.Store(scope, TestData.UnrelatedQuestion, TestData.ReturnAnswer, TestData.UnrelatedVector);
        CacheEntry priced = cache.Store(scope, TestData.UnrelatedQuestion, TestData.ReturnAnswer.WithUsage(s_usage), TestData.UnrelatedVector);
        time.Advance(TimeSpan.FromHours(1));

        CacheEntry hit = cache.FindExact(scope, TestData.UnrelatedQuestion).Entry!;

        Assert.Equal(s_usage, hit.Response.Usage);
        Assert.Equal(storedAt, hit.CreatedAt);
        Assert.Equal(InMemoryConstants.SizeEstimator.UsageBytes, priced.EstimatedBytes - plain.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData("6f9619ff-8b86-4d01-b42d-00cf4fc964ff")] // version 4
    [InlineData("ffffffff-ffff-7fff-bfff-ffffffffffff")] // version 7, in the year 10889
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public void Id_Without_A_Usable_Time_Gives_No_Creation_Time(string id) =>
        Assert.Null(new CacheEntry(Guid.Parse(id), TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer).CreatedAt);
}
