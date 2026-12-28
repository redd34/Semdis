using System.Text;
using System.Text.Json;
using Semdis.Abstractions.Sources;
using Semdis.InMemory;
using Semdis.Stores;

namespace Semdis.Tests;

/// <summary>What reaches the store of a cache that saves sources, what is refused, and that a refusal changes nothing.</summary>
public sealed class SourceGuardStoreTests
{
    private const string Question = "How do I return an item?";
    private static readonly float[] s_vector = [1, 0, 0, 0, 0, 0, 0, 0];
    private static readonly CacheScope s_scope = CoverageHelpers.Scope.Bind(new EmbedderIdentity("fake-8d", 8));
    private readonly InMemoryStore _inner = new(new InMemoryStoreOptions { SimilarityThreshold = 0.9f });

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CachedSource Full(string id = "a") => new(id)
    {
        Uri = "https://example.com/a",
        Title = "Title",
        Version = "7",
        Passage = "passage",
        Citations = [new CachedSourceSpan(0, 2)],
        Metadata = new Dictionary<string, JsonElement> { ["page"] = JsonSerializer.SerializeToElement(4), ["secret"] = JsonSerializer.SerializeToElement("s") },
    };

    private SourceGuardStore Guard(SemdisSourceContent save, Action<SemdisSourceOptions>? change = null, ISourcePolicy? policy = null, long? maxEntryBytes = null)
    {
        var options = new SemdisSourceOptions { Save = save };
        if (save > SemdisSourceContent.Ids)
        {
            options.MetadataFields.Add("page");
        }

        change?.Invoke(options);
        return new SourceGuardStore("docs", _inner, options, policy, maxEntryBytes);
    }

    private static ValueTask<StoreResult> StoreAsync(SourceGuardStore store, params CachedSource[] sources) =>
        store.TryStoreAsync(s_scope, Question, new CachedResponse("answer", sources), s_vector, cancellationToken: Ct);

    private static string Parts(CachedSource source) => string.Join(
        ',',
        source.Id,
        source.Version,
        source.Uri is null ? "-" : "uri",
        source.Title is null ? "-" : "title",
        source.Citations.Count,
        string.Join('+', source.Metadata.Keys),
        source.Passage ?? "-");

    [Theory]
    [InlineData(SemdisSourceContent.Ids, "a,7,-,-,0,,-")]
    [InlineData(SemdisSourceContent.References, "a,7,uri,title,1,page,-")]
    [InlineData(SemdisSourceContent.Passages, "a,7,uri,title,1,page,passage")]
    public async Task Only_What_The_Cache_Saves_Reaches_The_Store(SemdisSourceContent save, string expected)
    {
        Assert.True((await StoreAsync(Guard(save), Full())).IsStored);

        Assert.Equal(expected, Parts(Assert.Single((await _inner.FindExactAsync(s_scope, Question, Ct)).Entry!.Response.Sources)));
    }

    // Dropping sources makes a new response and a new entry, on the write and on the read. Neither may lose the other facts.
    [Theory]
    [InlineData(SemdisSourceContent.None)]
    [InlineData(SemdisSourceContent.Ids)]
    public async Task Usage_And_Creation_Time_Survive_When_Sources_Are_Dropped(SemdisSourceContent save)
    {
        var usage = new TokenUsage { InputTokens = 812, OutputTokens = 96 };
        CachedResponse response = new CachedResponse("answer", [Full()]).WithUsage(usage);
        await Guard(save).TryStoreAsync(s_scope, Question, response, s_vector, cancellationToken: Ct);
        CacheEntry written = (await _inner.FindExactAsync(s_scope, Question, Ct)).Entry!;
        StoreResult full = await _inner.TryStoreAsync(s_scope, Question, response, s_vector, cancellationToken: Ct);

        CacheEntry read = (await Guard(save).FindExactAsync(s_scope, Question, Ct)).Entry!;

        Assert.Equal((usage, usage), (written.Response.Usage, read.Response.Usage));
        Assert.Equal(full.Entry!.CreatedAt, read.CreatedAt);
        Assert.NotNull(read.CreatedAt);
    }

    [Theory]
    [InlineData(SemdisSourceContent.Ids, "a,7,-,-,0,,-")]
    [InlineData(SemdisSourceContent.References, "a,7,uri,title,1,page,-")]
    public async Task Stricter_Setting_Also_Holds_For_Entries_Written_Before_It(SemdisSourceContent save, string expected)
    {
        await StoreAsync(Guard(SemdisSourceContent.Passages, o => o.MetadataFields.Add("secret")), Full());
        SourceGuardStore stricter = Guard(save);

        CacheLookupResult exact = await stricter.FindExactAsync(s_scope, Question, Ct);
        CacheLookupResult similar = await stricter.FindSimilarAsync(s_scope, s_vector, cancellationToken: Ct);
        CacheLookupResult candidate = Assert.Single(await stricter.FindCandidatesAsync(s_scope, s_vector, 3, cancellationToken: Ct));

        Assert.Equal(expected, Parts(Assert.Single(candidate.Entry!.Response.Sources)));
        Assert.Equal(expected, Parts(Assert.Single(exact.Entry!.Response.Sources)));
        Assert.Equal(expected, Parts(Assert.Single(similar.Entry!.Response.Sources)));
        Assert.Equal((CacheMatchKind.Exact, CacheMatchKind.Semantic), (exact.MatchKind, similar.MatchKind));
    }

    [Fact]
    public async Task List_Without_An_Answer_Is_A_Miss_Once_The_Cache_Saves_No_Sources()
    {
        await _inner.StoreAsync(s_scope, Question, new CachedResponse([Full()]), s_vector, cancellationToken: Ct);

        SourceGuardStore none = Guard(SemdisSourceContent.None);

        Assert.False((await none.FindExactAsync(s_scope, Question, Ct)).IsHit);
        Assert.Empty(await none.FindCandidatesAsync(s_scope, s_vector, 3, cancellationToken: Ct));
        await Assert.ThrowsAsync<CacheEntryRefusedException>(async () => await none.TryStoreAsync(s_scope, "other", new CachedResponse([Full()]), s_vector, cancellationToken: Ct));
    }

    public static TheoryData<string, Action<SemdisSourceOptions>, CachedSource[], CachedSource[]> Limits
    {
        get
        {
            int bytes = Encoding.UTF8.GetByteCount(new CachedResponse("answer", [new CachedSource("é1")]).SerializeSources()!);
            return new()
            {
                { "source_count", o => o.MaxSources = 2, [new("a"), new("b")], [new("a"), new("b"), new("c")] },
                { "passage_length", o => o.MaxPassageChars = 3, [new("a") { Passage = "123" }], [new("a"), new("b") { Passage = "1234" }] },
                { "source_bytes", o => o.MaxTotalBytes = bytes, [new("é1")], [new("é12")] },
            };
        }
    }

    [Theory]
    [MemberData(nameof(Limits))]
    public async Task Sources_Over_A_Limit_Are_Refused_And_The_Old_Entry_Stays(string reason, Action<SemdisSourceOptions> limit, CachedSource[] atTheLimit, CachedSource[] over)
    {
        SourceGuardStore store = Guard(SemdisSourceContent.Passages, limit);
        StoreResult kept = await StoreAsync(store, atTheLimit);

        StoreResult refused = await StoreAsync(store, over);

        Assert.Equal((StoreStatus.RejectedTooLarge, reason), (refused.Status, refused.Reason));
        Assert.Equal(kept.Entry!.Id, (await _inner.FindExactAsync(s_scope, Question, Ct)).Entry!.Id);
        await Assert.ThrowsAsync<CacheEntryTooLargeException>(async () => await store.StoreAsync(s_scope, Question, new CachedResponse("answer", over), s_vector, cancellationToken: Ct));
    }

    [Theory]
    [InlineData(null, "source_policy")]
    [InlineData("untrusted", "untrusted")]
    [InlineData("throws", "source_policy_error")]
    public async Task Answer_That_The_Policy_Does_Not_Accept_Is_Not_Saved(string? code, string reason)
    {
        var policy = new DelegatePolicy(_ => code == "throws" ? throw new InvalidOperationException(code) : SourceDecision.Reject(code));
        SourceGuardStore store = Guard(SemdisSourceContent.References, policy: policy);

        StoreResult refused = await StoreAsync(store, Full());

        Assert.Equal((StoreStatus.RejectedByPolicy, reason), (refused.Status, refused.Reason));
        Assert.False((await _inner.FindExactAsync(s_scope, Question, Ct)).IsHit);
        await Assert.ThrowsAsync<CacheEntryRefusedException>(async () => await store.StoreAsync(s_scope, Question, new CachedResponse("answer", [Full()]), s_vector, cancellationToken: Ct));
    }

    [Fact]
    public async Task Policy_Sees_What_Would_Be_Saved_And_Is_Not_Asked_Without_Sources()
    {
        var seen = new List<SourcePolicyContext>();
        SourceGuardStore store = Guard(SemdisSourceContent.References, policy: new DelegatePolicy(context =>
        {
            seen.Add(context);
            return SourceDecision.Accept;
        }));

        await StoreAsync(store);
        await StoreAsync(store, Full());

        SourcePolicyContext context = Assert.Single(seen);
        Assert.Equal(("docs", s_scope, Question), (context.CacheName, context.Scope, context.Question));
        Assert.Equal("a,7,uri,title,1,page,-", Parts(Assert.Single(context.Sources)));
    }

    [Theory]
    [InlineData(true, 3)]
    [InlineData(false, 1)]
    public async Task Entry_Gets_One_Tag_For_Each_Document_Only_When_Removal_By_Source_Is_Allowed(bool allow, int expected)
    {
        SourceGuardStore store = Guard(SemdisSourceContent.Ids, o => o.AllowRemovalBySource = allow);

        StoreResult result = await store.TryStoreAsync(
            s_scope, Question, new CachedResponse("answer", [new("a"), new("b"), new("a")]), s_vector, new CacheEntryOptions { Tags = ["own"], TimeToLive = TimeSpan.FromHours(1) }, Ct);

        Assert.Equal(expected, result.Entry!.Tags.Count);
        Assert.Equal("own", result.Entry.Tags[0]);
        Assert.NotNull(result.Entry.ExpiresAt);
    }

    [Fact]
    public async Task Entry_Limit_Counts_The_Text_The_Vector_The_Tags_And_The_Sources()
    {
        // Two passages of one document give one tag, which the entry keeps once.
        var response = new CachedResponse("é", [new CachedSource("a"), new CachedSource("a")]);
        long bytes = Question.Length + 2 + (8 * sizeof(float)) + "own".Length + response.Sources[0].RemovalTag.Length + response.SerializeSources()!.Length;
        ValueTask<StoreResult> Store(long limit) => Guard(SemdisSourceContent.Ids, maxEntryBytes: limit)
            .TryStoreAsync(s_scope, Question, response, s_vector, new CacheEntryOptions { Tags = ["own"] }, Ct);

        StoreResult refused = await Store(bytes - 1);

        Assert.Equal((StoreStatus.RejectedTooLarge, "entry_bytes", bytes), (refused.Status, refused.Reason, refused.EstimatedBytes));
        Assert.True((await Store(bytes)).IsStored);
    }

    private sealed class DelegatePolicy(Func<SourcePolicyContext, SourceDecision> evaluate) : ISourcePolicy
    {
        public SourceDecision Evaluate(SourcePolicyContext context) => evaluate(context);
    }
}
