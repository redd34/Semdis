using Microsoft.Extensions.AI;
using Semdis.Abstractions.Sources;
using Semdis.Extensions.AI.Runtime;

namespace Semdis.Extensions.AI.Tests;

/// <summary>Answers with citations, in a cache that saves sources: what is saved, what is refused, and what a served answer gives back.</summary>
public sealed class CitationTests
{
    private const string Q = "how do i return an item";
    private const string Answer = "Use the portal. Refunds take 5 days.";

    private static Rig Serve(SemdisSourceContent save = SemdisSourceContent.Passages, Action<SemdisCacheOptions>? cache = null, Action<SemdisChatBuilder>? builder = null, Action<ISemdisCacheBuilder>? store = null) =>
        Rig.Serve(builder: builder, cache: o => { o.Sources.Save = save; cache?.Invoke(o); }, store: store);

    private static TextSpanAnnotatedRegion At(int? start, int? end) => new() { StartIndex = start, EndIndex = end };

    private static CitationAnnotation Cite(string? file, string? link = null, params AnnotatedRegion[] at) => new()
    {
        FileId = file,
        Url = link is null ? null : new Uri(link),
        Title = "Returns",
        Snippet = "Open the portal",
        AnnotatedRegions = at,
    };

    private static ChatResponse Reply(params AIContent[] contents) => new(new ChatMessage(ChatRole.Assistant, contents)) { FinishReason = ChatFinishReason.Stop };

    private static ChatResponseUpdate[] Stream(params AIContent[] contents) =>
        [.. contents.Select(content => new ChatResponseUpdate(ChatRole.Assistant, [content])), new ChatResponseUpdate { FinishReason = ChatFinishReason.Stop }];

    private static async Task<IReadOnlyList<CachedSource>> SavedAsync(Rig rig) =>
        (await rig.Store.Inner.FindExactAsync(rig.ScopeFor(Q), Q, TestContext.Current.CancellationToken)).Entry!.Response.Sources;

    // The same answer as different clients report it. Positions count from the start of the content, or of the message for a content without text.
    public static TheoryData<string, AIContent[]> Shapes => new()
    {
        { "one content", [new TextContent(Answer) { Annotations = [Cite("f1", null, At(8, 14)), Cite(null, "https://kb.test/refunds", At(16, 23))] }] },
        { "one content per sentence", [new TextContent("Use the portal. ") { Annotations = [Cite("f1", null, At(8, 14))] }, new TextContent("Refunds take 5 days.") { Annotations = [Cite(null, "https://kb.test/refunds", At(0, 7))] }] },
        { "after the text, as OpenAI streams", [new TextContent("Use the portal. "), new TextContent("Refunds take 5 days."), new AIContent { Annotations = [Cite("f1", null, At(8, 14)), Cite(null, "https://kb.test/refunds", At(16, 23))] }] },
    };

    [Theory]
    [MemberData(nameof(Shapes))]
    public async Task Citations_Are_Saved_With_Positions_In_The_Whole_Answer(string shape, AIContent[] contents)
    {
        _ = shape;
        foreach (bool streaming in new[] { false, true })
        {
            using Rig rig = Serve();
            rig.Inner.Respond = _ => Reply(contents);
            rig.Inner.Updates = _ => Stream(contents);

            _ = streaming ? (object)await rig.StreamAsync(Q) : await rig.SendAsync(Q);

            Assert.Equal(ChatAdmissionResult.Stored, rig.Observer.Single.Admission);
            IReadOnlyList<CachedSource> saved = await SavedAsync(rig);
            Assert.Equal([("f1", null, 8, 14), ("https://kb.test/refunds", "https://kb.test/refunds", 16, 23)], saved.Select(s => (s.Id, s.Uri, s.Citations[0].Start, s.Citations[0].End)));
            Assert.All(saved, source => Assert.Equal(("Returns", "Open the portal"), (source.Title, source.Passage)));
        }
    }

    [Fact]
    public async Task Citation_Without_A_Position_Is_Saved_Without_One()
    {
        using Rig rig = Serve();
        rig.Inner.Updates = _ => Stream(new TextContent(Answer), new TextContent(string.Empty) { Annotations = [Cite("f1")] }); // as Anthropic streams

        await rig.StreamAsync(Q);

        Assert.Empty(Assert.Single(await SavedAsync(rig)).Citations);
    }

    // As Anthropic answers: one content for each claim, and its citations have no positions. Joining the contents must not lose which claim they are for.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Citation_Of_A_Whole_Content_Keeps_Its_Part_Of_The_Answer(bool streaming)
    {
        using Rig rig = Serve();
        AIContent[] contents = [new TextContent("Use the portal. "), new TextContent("Refunds take 5 days.") { Annotations = [Cite("f1")] }];
        rig.Inner.Respond = _ => Reply(contents);
        rig.Inner.Updates = _ => Stream(contents);

        _ = streaming ? (object)await rig.StreamAsync(Q) : await rig.SendAsync(Q);

        Assert.Equal([new(16, 36)], Assert.Single(await SavedAsync(rig)).Citations);
    }

    [Fact]
    public async Task Source_Cited_In_Several_Places_Is_Saved_Once()
    {
        using Rig rig = Serve();
        rig.Inner.Respond = _ => Reply(new TextContent(Answer) { Annotations = [Cite("f1", null, At(0, 3)), Cite("f1", null, At(8, 14), At(16, 23))] });

        await rig.SendAsync(Q);

        Assert.Equal([new(0, 3), new(8, 14), new(16, 23)], Assert.Single(await SavedAsync(rig)).Citations);
    }

    public static TheoryData<string, AIAnnotation> Unsupported => new()
    {
        { "not a citation", new AIAnnotation() },
        { "neither file nor link", Cite(null) },
        { "past the end of the answer", Cite("f1", null, At(0, 1000)) },
        { "ends before it starts", Cite("f1", null, At(5, 2)) },
        { "half a position", Cite("f1", null, At(5, null)) },
        { "another kind of position", Cite("f1", null, new AnnotatedRegion()) },
        { "an id that is too long", Cite(new string('x', CachedSource.MaxIdLength + 1)) },
    };

    [Theory]
    [MemberData(nameof(Unsupported))]
    public async Task Answer_With_An_Annotation_That_Cannot_Be_Saved_Is_Not_Cached(string kind, AIAnnotation annotation)
    {
        _ = kind;
        AIContent[][] shapes = [[new TextContent(Answer) { Annotations = [annotation] }], [new TextContent(Answer), new AIContent { Annotations = [annotation] }]];
        foreach (AIContent[] contents in shapes)
        {
            using Rig rig = Serve();
            rig.Inner.Respond = _ => Reply(contents);
            rig.Inner.Updates = _ => Stream(contents);

            Assert.Equal(Answer, (await rig.SendAsync(Q)).Text);
            Assert.Equal(Answer, string.Concat((await rig.StreamAsync(Q)).Select(u => u.Text)));

            Assert.All(rig.Observer.Outcomes, outcome => Assert.Equal("unsupported_citation", outcome.AdmissionCode));
            Assert.Equal(0, rig.Store.StoreCalls);
        }
    }

    [Theory]
    [InlineData(CacheEntryOptions.MaxSources + 1, 1)]
    [InlineData(1, 1_000_001)]
    public async Task More_Citations_Than_Any_Cache_Saves_Are_Not_Collected(int sources, int places)
    {
        using Rig rig = Serve();
        AnnotatedRegion[] at = [.. Enumerable.Repeat(At(0, 1), places)];
        rig.Inner.Updates = _ => Stream([new TextContent(Answer), .. Enumerable.Range(0, sources).Select(i => new AIContent { Annotations = [Cite("f" + i, null, at)] })]);

        await rig.StreamAsync(Q);

        Assert.Equal("unsupported_citation", rig.Observer.Single.AdmissionCode);
    }

    // What a database store returns after Sources:Save was turned off: the text of an answer that had citations.
    [Fact]
    public async Task Cited_Answer_Is_Not_Served_Once_The_Cache_No_Longer_Returns_Its_Citations()
    {
        using Rig rig = Serve(SemdisSourceContent.None);
        await rig.Store.Inner.StoreAsync(rig.ScopeFor(Q), Q, new CachedResponse("cited"), await rig.Embedder.EmbedAsync(Q, TestContext.Current.CancellationToken), new CacheEntryOptions { Tags = ["semdis:serve", "semdis:sources"] }, TestContext.Current.CancellationToken);

        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);

        Assert.Equal((ChatOutcomeKind.HitRejected, "sources_missing"), (rig.Observer.Single.Kind, rig.Observer.Single.RejectionCode));
    }

    // Without this the question would call the provider on every request, for as long as the old entry lives.
    [Fact]
    public async Task Answer_That_Lost_Its_Citations_Is_Replaced_By_The_Next_One()
    {
        using Rig rig = Serve(SemdisSourceContent.None);
        await rig.Store.Inner.StoreAsync(rig.ScopeFor(Q), Q, new CachedResponse("cited"), await rig.Embedder.EmbedAsync(Q, TestContext.Current.CancellationToken), new CacheEntryOptions { Tags = ["semdis:serve", "semdis:sources"] }, TestContext.Current.CancellationToken);

        await rig.SendAsync(Q);
        Assert.Equal(ChatAdmissionResult.Replaced, rig.Observer.Single.Admission);

        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);
        Assert.Equal(1, rig.Inner.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replay_Factory_That_Drops_The_Sources_Does_Not_Serve_The_Answer(bool streaming)
    {
        using Rig rig = Rig.Serve(deps: d => d.Replay = new TextOnlyReplay(), cache: o => o.Sources.Save = SemdisSourceContent.References);
        rig.Inner.Respond = _ => Reply(new TextContent(Answer) { Annotations = [Cite("f1", null, At(8, 14))] });
        await rig.SendAsync(Q);

        _ = streaming ? (object)await rig.StreamAsync(Q) : await rig.SendAsync(Q);

        Assert.Equal(2, rig.Inner.Calls);
        Assert.Equal((ChatOutcomeKind.HitRejected, "replay_error"), (rig.Observer.Outcomes[^1].Kind, rig.Observer.Outcomes[^1].RejectionCode));
    }

    [Fact]
    public async Task Replay_Factory_That_Drops_Nothing_Serves_An_Answer_Without_Sources()
    {
        using Rig rig = Rig.Serve(deps: d => d.Replay = new TextOnlyReplay(), cache: o => o.Sources.Save = SemdisSourceContent.References);
        await rig.SendAsync(Q);

        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);
        Assert.Equal(1, rig.Inner.Calls);
    }

    // The properties of a citation ignore case, the fields of a source do not.
    [Fact]
    public async Task Source_With_Fields_That_Differ_Only_In_Case_Is_Served()
    {
        System.Text.Json.JsonElement four = System.Text.Json.JsonSerializer.SerializeToElement(4);
        var source = new CachedSource("f1") { Metadata = new Dictionary<string, System.Text.Json.JsonElement> { ["Page"] = four, ["page"] = four } };
        using Rig rig = Serve(
            cache: o => { o.Sources.MetadataFields.Add("Page"); o.Sources.MetadataFields.Add("page"); },
            builder: chat => chat.UseSourceProvider((_, _) => ValueTask.FromResult<IReadOnlyCollection<CachedSource>>([source])));
        await rig.SendAsync(Q);
        Assert.Equal(2, (await SavedAsync(rig))[0].Metadata.Count);

        ChatResponse served = await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Single(Assert.Single(served.Messages[0].Contents).Annotations!);
    }

    // The text of a response with several messages has a line break between them, so a position in one message is not a position in the answer.
    [Fact]
    public async Task Citations_Of_A_Response_With_Several_Messages_Are_Not_Saved_At_The_Wrong_Place()
    {
        using Rig rig = Rig.Serve(deps: d => d.Admission = new AdmitAll(), cache: o => o.Sources.Save = SemdisSourceContent.References);
        rig.Inner.Respond = _ => new ChatResponse([new ChatMessage(ChatRole.Assistant, "ab"), new ChatMessage(ChatRole.Assistant, [new TextContent("cd") { Annotations = [Cite("f1", null, At(0, 2))] }])]) { FinishReason = ChatFinishReason.Stop };

        await rig.SendAsync(Q);

        Assert.True(rig.Observer.Single.Admission == ChatAdmissionResult.Stored, rig.Observer.Single.AdmissionCode);
        Assert.Empty(await SavedAsync(rig));
    }

    [Fact]
    public async Task Entry_With_Sources_Is_Marked()
    {
        using Rig rig = Serve(builder: chat => chat.UseSourceProvider((_, _) => ValueTask.FromResult<IReadOnlyCollection<CachedSource>>([new("a")])));

        await rig.SendAsync(Q);

        Assert.Contains("semdis:sources", (await rig.Store.Inner.FindExactAsync(rig.ScopeFor(Q), Q, TestContext.Current.CancellationToken)).Entry!.Tags);
    }

    [Fact]
    public async Task Content_That_Is_More_Than_A_Citation_Is_Still_Not_Text()
    {
        using Rig rig = Serve();
        rig.Inner.Respond = _ => Reply(new TextContent(Answer), new AIContent { Annotations = [Cite("f1")], RawRepresentation = "a tool call" });

        await rig.SendAsync(Q);

        Assert.Equal("non_text", rig.Observer.Single.AdmissionCode);
    }

    [Theory]
    [InlineData(SemdisSourceContent.Ids)]
    [InlineData(SemdisSourceContent.References)]
    [InlineData(SemdisSourceContent.Passages)]
    public async Task Served_Answer_Has_The_Citations_As_Far_As_The_Cache_Saves_Them(SemdisSourceContent save)
    {
        using Rig rig = Serve(save);
        rig.Inner.Respond = _ => Reply(new TextContent(Answer) { Annotations = [Cite("f1", "https://kb.test/returns", At(8, 14)), Cite(null, "https://kb.test/refunds")] });
        await rig.SendAsync(Q);

        ChatResponse served = await rig.SendAsync(Q);

        Assert.Equal(1, rig.Inner.Calls);
        TextContent content = Assert.IsType<TextContent>(Assert.Single(served.Messages[0].Contents));
        Assert.Equal(Answer, content.Text);
        CitationAnnotation[] citations = [.. content.Annotations!.Cast<CitationAnnotation>()];
        bool references = save != SemdisSourceContent.Ids;
        Assert.Equal([("f1", references ? "https://kb.test/returns" : null), (null, "https://kb.test/refunds")], citations.Select(c => (c.FileId, c.Url?.OriginalString)));
        Assert.All(citations, c => Assert.Equal((references ? "Returns" : null, save == SemdisSourceContent.Passages ? "Open the portal" : null), (c.Title, c.Snippet)));
        TextSpanAnnotatedRegion? at = citations[0].AnnotatedRegions?.Cast<TextSpanAnnotatedRegion>().Single();
        Assert.Equal(references ? "portal" : null, at is null ? null : content.Text[at.StartIndex!.Value..at.EndIndex!.Value]);
    }

    [Fact]
    public async Task Joined_Replayed_Stream_Is_The_Served_Response()
    {
        using var rig = Rig.Serve(o => o.ReplayChunkChars = 4, cache: o => o.Sources.Save = SemdisSourceContent.References);
        rig.Inner.Respond = _ => Reply(new TextContent(Answer) { Annotations = [Cite("f1", "https://kb.test/returns", At(8, 14))] });
        await rig.SendAsync(Q);

        ChatResponse served = await rig.SendAsync(Q);
        ChatResponse joined = (await rig.StreamAsync(Q)).ToChatResponse();

        Assert.Equal(1, rig.Inner.Calls);
        Assert.Equal(System.Text.Json.JsonSerializer.Serialize(served.Messages, AIJsonUtilities.DefaultOptions), System.Text.Json.JsonSerializer.Serialize(joined.Messages, AIJsonUtilities.DefaultOptions));
        Assert.Equal(served.FinishReason, joined.FinishReason);
        Assert.Equal(served.AdditionalProperties, joined.AdditionalProperties);
    }

    [Theory]
    [InlineData("untrusted", ChatAdmissionResult.RejectedByPolicy, "untrusted")]
    [InlineData(null, ChatAdmissionResult.RejectedTooLarge, "source_count")]
    public async Task Refusal_By_The_Cache_Is_Reported_With_Its_Reason(string? policy, ChatAdmissionResult result, string code)
    {
        using Rig rig = Serve(
            cache: o => o.Sources.MaxSources = policy is null ? 1 : 20,
            builder: chat => chat.UseSourceProvider((_, _) => ValueTask.FromResult<IReadOnlyCollection<CachedSource>>([new("a"), new("b")])),
            store: policy is null ? null : c => c.UseSourcePolicy(_ => new RefusingPolicy(policy)));

        await rig.SendAsync(Q);

        Assert.Equal((result, code), (rig.Observer.Single.Admission, rig.Observer.Single.AdmissionCode));
    }

    // A cache that hides its engine does not say whether it saves sources.
    [Fact]
    public async Task Cited_Answer_Is_Not_Cached_When_The_Cache_Does_Not_Say_That_It_Saves_Sources()
    {
        using var rig = Rig.Create(o => o.Mode = SemdisChatMode.Serve, opaque: true, cache: o => o.Sources.Save = SemdisSourceContent.References);
        rig.Inner.Respond = _ => Reply(new TextContent(Answer) { Annotations = [Cite("f1")] });

        await rig.SendAsync(Q);

        Assert.Equal("non_text", rig.Observer.Single.AdmissionCode);
    }

    private sealed class TextOnlyReplay : IChatReplayFactory
    {
        public ChatResponse CreateResponse(ChatServedAnswer answer) => new(new ChatMessage(ChatRole.Assistant, answer.Text)) { FinishReason = ChatFinishReason.Stop };

        public IReadOnlyList<ChatResponseUpdate> CreateUpdates(ChatServedAnswer answer, int chunkChars) => [new ChatResponseUpdate(ChatRole.Assistant, answer.Text) { FinishReason = ChatFinishReason.Stop }];
    }

    private sealed class AdmitAll : IChatAdmissionPolicy
    {
        public ChatAdmissionDecision Evaluate(ChatAdmissionCandidate candidate, SemdisChatOptions options) => ChatAdmissionDecision.Allow;
    }

    private sealed class RefusingPolicy(string code) : ISourcePolicy
    {
        public SourceDecision Evaluate(SourcePolicyContext context) => SourceDecision.Reject(code);
    }
}
