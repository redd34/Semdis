using System.Text.Json;
using Microsoft.Extensions.AI;
using Semdis.Abstractions.Sources;
using Semdis.Extensions.AI.Sources;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Extensions.AI.Tests;

/// <summary><c>UseSourceProvider</c>: the documents that the application itself put into the prompt.</summary>
public sealed class SourceProviderTests
{
    private const string Q = "how do i return an item";

    private static readonly AsyncLocal<IReadOnlyList<Hit>?> s_searched = new();

    private static Rig Serve(Func<ChatSourceContext, CancellationToken, ValueTask<IReadOnlyCollection<CachedSource>>> provider, SemdisSourceContent save = SemdisSourceContent.Passages, Action<SemdisChatDependenciesBuilder>? deps = null) =>
        Rig.Serve(builder: chat => chat.UseSourceProvider(provider), deps: deps, cache: o => { o.Sources.Save = save; o.Sources.MetadataFields.Add("page"); });

    private static ValueTask<IReadOnlyCollection<CachedSource>> Sources(params CachedSource[] sources) => new(sources);

    private static async Task<IReadOnlyList<CachedSource>> SavedAsync(Rig rig) =>
        (await rig.Store.Inner.FindExactAsync(rig.ScopeFor(Q), Q, TestContext.Current.CancellationToken)).Entry!.Response.Sources;

    // End to end with a type of the application: search, answer, serve the reworded question with the same documents.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Documents_Of_The_Request_Are_Saved_And_Served(bool streaming)
    {
        var mapper = new HitMapper();
        using Rig rig = Serve((_, _) => new(mapper.MapAll(s_searched.Value!)));
        s_searched.Value = [new("returns.md", "Open the portal", 3), new("refunds.md", "5 days", 1)];

        _ = streaming ? (object)await rig.StreamAsync(Q) : await rig.SendAsync(Q);
        ChatResponse served = await rig.SendAsync("return an item how do i");

        Assert.Equal(1, rig.Inner.Calls);
        CitationAnnotation[] citations = [.. served.Messages[0].Contents[0].Annotations!.Cast<CitationAnnotation>()];
        Assert.Equal([("returns.md", "Open the portal", 3), ("refunds.md", "5 days", 1)], citations.Select(c => (c.FileId, c.Snippet, ((JsonElement)c.AdditionalProperties!["page"]!).GetInt32())));
    }

    // A server reads a stream on whatever request state it has by then. The documents must be those of the request that the scope belongs to.
    [Theory]
    [InlineData(false, "alice.md")]
    [InlineData(true, "none")]
    public async Task Stream_That_Someone_Else_Reads_On_Keeps_The_Documents_Of_Its_Request(bool startsWithoutFlow, string expected)
    {
        var mapper = new HitMapper();
        using Rig rig = Serve((_, _) => new(mapper.MapAll(s_searched.Value ?? [new("none", "text", 1)])));
        s_searched.Value = [new("alice.md", "text", 1)];
        await using IAsyncEnumerator<ChatResponseUpdate> stream = rig.Client.GetStreamingResponseAsync(Rig.Ask(Q), Rig.Opts(), TestContext.Current.CancellationToken).GetAsyncEnumerator(TestContext.Current.CancellationToken);
        Task<bool> first;
        using (startsWithoutFlow ? ExecutionContext.SuppressFlow() : default(IDisposable))
        {
            first = stream.MoveNextAsync().AsTask();
        }

        Assert.True(await first);

        s_searched.Value = [new("bob.md", "text", 1)];
        while (await stream.MoveNextAsync())
        {
            // read to the end
        }

        Assert.Equal(expected, Assert.Single(await SavedAsync(rig)).Id);
    }

    [Fact]
    public async Task Provider_Sees_The_Request_The_Answer_And_What_The_Model_Cited()
    {
        ChatSourceContext seen = default;
        using Rig rig = Serve((context, _) =>
        {
            seen = context;
            return Sources();
        });
        rig.Inner.Respond = _ => Cited(("f1", null, 0));

        await rig.SendAsync(Q);

        Assert.Equal((Q, "first. second."), (seen.Request.Question, seen.Answer));
        Assert.Equal("f1", Assert.Single(seen.Citations).Id);
        Assert.Single(await SavedAsync(rig)); // the citation stays when the application adds nothing
    }

    // The model cites "first." and "second."; each source is written as id, title, version, passage and the starts of its places.
    public static TheoryData<string, CachedSource[], (string File, string? Snippet, int Start)[], string[]> Joins => new()
    {
        { "own values win, and the place is the citation's", [new("f1") { Title = "Own", Version = "7", Passage = "a long text about b" }], [("f1", "about", 0)], ["f1 Own 7 'a long text about b' 0"] },
        { "each citation goes to the passage it quotes", [new("f1") { Passage = "refunds" }, new("f1") { Passage = "who may return" }], [("f1", "who", 0), ("f1", "refunds", 7)], ["f1 Model - 'refunds' 7", "f1 Model - 'who may return' 0"] },
        { "a document without a passage keeps the citations apart", [new("f1") { Version = "7" }], [("f1", "who", 0), ("f1", "refunds", 7)], ["f1 Model 7 'who' 0", "f1 Model 7 'refunds' 7"] },
        { "a citation that could mean two passages stays its own", [new("f1") { Version = "7", Passage = "a" }, new("f1") { Version = "7", Passage = "b" }], [("f1", null, 0)], ["f1 - 7 'a' ", "f1 - 7 'b' ", "f1 Model 7 '' 0"] },
        { "an unclear citation gets only what the passages agree on", [new("f1") { Version = "7", Title = "Page 3", Passage = "x who" }, new("f1") { Version = "7", Title = "Page 8", Passage = "y who" }], [("f1", "who", 0)], ["f1 Page 3 7 'x who' ", "f1 Page 8 7 'y who' ", "f1 Model 7 'who' 0"] },
        { "other documents stay", [new("own")], [("f1", null, 0)], ["own - - '' ", "f1 Model - '' 0"] },
    };

    [Theory]
    [MemberData(nameof(Joins))]
    public async Task Citations_Are_Joined_With_The_Documents_They_Mean(string rule, CachedSource[] own, (string File, string? Snippet, int Start)[] cited, string[] expected)
    {
        _ = rule;
        using Rig rig = Serve((_, _) => Sources(own));
        rig.Inner.Respond = _ => Cited(cited);

        await rig.SendAsync(Q);

        Assert.Equal(expected, (await SavedAsync(rig)).Select(s => $"{s.Id} {s.Title ?? "-"} {s.Version ?? "-"} '{s.Passage}' {string.Join(",", s.Citations.Select(c => c.Start))}"));
    }

    [Theory]
    [InlineData("throws", ChatAdmissionResult.Failed)]
    [InlineData("returns null", ChatAdmissionResult.Failed)]
    [InlineData("cites past the end of the answer", ChatAdmissionResult.Failed)]
    [InlineData("never ends", ChatAdmissionResult.TimedOut)]
    [InlineData("ends too late", ChatAdmissionResult.TimedOut)]
    [InlineData("returns a list that blocks", ChatAdmissionResult.TimedOut)]
    public async Task Answer_Whose_Sources_Are_Not_Known_Is_Returned_But_Not_Cached(string kind, ChatAdmissionResult result)
    {
        using var release = new ManualResetEventSlim();
        Rig? started = null;
        void PassDeadline() => started!.Time.Advance(new SemdisChatOptions().Timeouts.Admission);
        using Rig rig = Serve(async (_, _) =>
        {
            switch (kind)
            {
                case "throws":
                    throw new TimeoutException("the search is down");
                case "returns null":
                    return null!;
                case "cites past the end of the answer":
                    return [new CachedSource("a") { Citations = [new(0, 100)] }];
                case "never ends":
                    PassDeadline();
                    await new TaskCompletionSource().Task;
                    break;
                case "ends too late":
                    PassDeadline();
                    break;
                default:
                    return new BlockingList(PassDeadline, release);
            }

            return [new CachedSource("a")];
        });
        started = rig;

        ChatResponse response = await rig.SendAsync(Q);
        release.Set();

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(result, rig.Observer.Single.Admission);
        Assert.Equal(0, rig.Store.StoreCalls);
    }

    [Fact]
    public async Task Switch_To_Bypass_While_The_Provider_Runs_Stops_The_Write()
    {
        Rig? started = null;
        using Rig rig = Serve((_, _) =>
        {
            started!.Options.Set(new SemdisChatOptions { Mode = SemdisChatMode.Bypass }, started.Name);
            return Sources(new CachedSource("a"));
        });
        started = rig;

        await rig.SendAsync(Q);

        Assert.Equal((ChatAdmissionResult.SkippedModeChanged, 0), (rig.Observer.Single.Admission, rig.Store.StoreCalls));
    }

    [Fact]
    public async Task Cache_That_Saves_No_Sources_Does_Not_Ask()
    {
        int asked = 0;
        using Rig rig = Serve((_, _) => { asked++; return Sources(new CachedSource("a")); }, SemdisSourceContent.None);

        await rig.SendAsync(Q);

        Assert.Equal((0, ChatAdmissionResult.Stored), (asked, rig.Observer.Single.Admission));
    }

    [Fact]
    public async Task Hit_Verifier_Can_Reject_An_Answer_From_An_Outdated_Document()
    {
        string current = "7";
        var verifier = new ScriptedVerifier { Script = (hit, _) => new(hit.Sources.All(s => s.Version == Volatile.Read(ref current)) ? ChatHitVerdict.Accept : ChatHitVerdict.Reject("outdated")) };
        using Rig rig = Serve((_, _) => Sources(new CachedSource("returns.md") { Version = "7" }), SemdisSourceContent.References, d => d.Verifier = verifier);
        await rig.SendAsync(Q);

        await rig.SendAsync(Q);
        Volatile.Write(ref current, "8");
        await rig.SendAsync(Q);

        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.ServedExact, ChatOutcomeKind.HitRejected], rig.Observer.Outcomes.Select(o => o.Kind));
        Assert.Equal(2, rig.Inner.Calls);
    }

    [Fact]
    public void Later_Builder_Wins()
    {
        var first = new SemdisChatBuilder("faq");
        first.UseSingleTenantScope("a", "1").UseSourceProvider((_, _) => Sources());
        var later = new SemdisChatBuilder("faq");
        var provider = new NoSources();

        Assert.NotNull(first.Merge(later).Build(services: null, monitor: null, []).SourceProvider);
        later.UseSourceProvider(provider);
        Assert.Same(provider, first.Merge(later).Build(services: null, monitor: null, []).SourceProvider);
    }

    private static ChatResponse Cited(params (string File, string? Snippet, int Start)[] citations) => new(new ChatMessage(ChatRole.Assistant, [new TextContent("first. second.")
    {
        Annotations = [.. citations.Select(c => new CitationAnnotation { FileId = c.File, Title = "Model", Snippet = c.Snippet, AnnotatedRegions = [new TextSpanAnnotatedRegion { StartIndex = c.Start, EndIndex = c.Start + 6 }] })],
    }]))
    {
        FinishReason = ChatFinishReason.Stop,
    };

    private sealed class BlockingList(Action started, ManualResetEventSlim release) : IReadOnlyCollection<CachedSource>
    {
        public int Count => 1;

        public IEnumerator<CachedSource> GetEnumerator()
        {
            started();
            release.Wait(TimeSpan.FromSeconds(30));
            yield return new CachedSource("a");
        }

        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private sealed record Hit(string File, string Text, int Page);

    private sealed class HitMapper : ICachedSourceMapper<Hit>
    {
        public CachedSource Map(Hit document) => new(document.File) { Passage = document.Text, Metadata = new Dictionary<string, JsonElement> { ["page"] = JsonSerializer.SerializeToElement(document.Page), ["secret"] = JsonSerializer.SerializeToElement("x") } };
    }

    private sealed class NoSources : IChatSourceProvider
    {
        public ValueTask<IReadOnlyCollection<CachedSource>> GetSourcesAsync(ChatSourceContext context, CancellationToken cancellationToken) => Sources();
    }
}
