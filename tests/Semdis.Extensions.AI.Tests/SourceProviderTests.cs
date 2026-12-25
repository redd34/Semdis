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

    [Fact]
    public async Task Own_Values_Win_Over_A_Citation_Of_The_Same_Document_And_Other_Citations_Stay()
    {
        ChatSourceContext seen = default;
        using Rig rig = Serve((context, _) =>
        {
            seen = context;
            return Sources(new("f1") { Title = "Own title", Version = "7" }, new("f1") { Passage = "second passage" }, new("own"));
        });
        var cited = new CitationAnnotation { FileId = "f1", Title = "Model title", Snippet = "snippet", AnnotatedRegions = [new TextSpanAnnotatedRegion { StartIndex = 0, EndIndex = 3 }] };
        rig.Inner.Respond = _ => new(new ChatMessage(ChatRole.Assistant, [new TextContent("answer") { Annotations = [cited, new CitationAnnotation { FileId = "other" }] }])) { FinishReason = ChatFinishReason.Stop };

        await rig.SendAsync(Q);

        Assert.Equal((Q, "answer", 2), (seen.Request.Question, seen.Answer, seen.Citations.Count));
        Assert.Equal(
            [("f1", "Own title", "7", "snippet", 1), ("f1", null, null, "second passage", 0), ("own", null, null, null, 0), ("other", null, null, null, 0)],
            (await SavedAsync(rig)).Select(s => (s.Id, s.Title, s.Version, s.Passage, s.Citations.Count)));
    }

    [Theory]
    [InlineData("throws", ChatAdmissionResult.Failed)]
    [InlineData("returns null", ChatAdmissionResult.Failed)]
    [InlineData("never ends", ChatAdmissionResult.TimedOut)]
    [InlineData("ends too late", ChatAdmissionResult.TimedOut)]
    public async Task Answer_Whose_Sources_Are_Not_Known_Is_Returned_But_Not_Cached(string kind, ChatAdmissionResult result)
    {
        Rig? started = null;
        using Rig rig = Serve(async (_, _) =>
        {
            TimeSpan deadline = new SemdisChatOptions().Timeouts.Admission;
            started!.Time.Advance(kind is "never ends" or "ends too late" ? deadline : TimeSpan.Zero);
            await (kind is "never ends" ? new TaskCompletionSource().Task : Task.CompletedTask);
            return kind is "throws" ? throw new TimeoutException("the search is down") : null!;
        });
        started = rig;

        ChatResponse response = await rig.SendAsync(Q);

        Assert.Equal("answer 1", response.Text);
        Assert.Equal(result, rig.Observer.Single.Admission);
        Assert.Equal(0, rig.Store.StoreCalls);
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
