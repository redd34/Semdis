using System.Text.Json;
using Google.Protobuf.Collections;
using Microsoft.Extensions.AI;
using Qdrant.Client.Grpc;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Sources;
using Semdis.Extensions.AI.Interfaces;
using Semdis.Extensions.AI.Observation;
using Semdis.Extensions.AI.Options;
using Semdis.Extensions.AI.Verification;

namespace Semdis.Storage.Qdrant.Tests;

/// <summary>Points of the application's own collections as sources of an answer.</summary>
public sealed class QdrantSourceMapperTests(QdrantFixture server)
{
    private static readonly QdrantSourceMapperOptions s_fields = new() { IdField = "file", UriField = "link", TitleField = "title", VersionField = "revision", PassageField = "text" };

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static void Fill(MapField<string, Value> payload)
    {
        payload["file"] = "returns.md";
        payload["link"] = "https://kb.test/returns";
        payload["title"] = "Returns";
        payload["revision"] = 7;
        payload["text"] = "Open the portal";
        payload["page"] = 3;
        payload["score"] = 0.5;
        payload["public"] = true;
        payload["owner"] = new Value { NullValue = NullValue.NullValue };
        payload["tags"] = new[] { "a", "b" };
        payload["place"] = new Value { StructValue = new Struct { Fields = { ["shelf"] = 2 } } };
    }

    private static string Describe(CachedSource source) =>
        $"{source.Id}|{source.Uri}|{source.Title}|{source.Version}|{source.Passage}|" + string.Join(",", source.Metadata.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + "=" + f.Value.GetRawText()));

    [Fact]
    public void SearchResultAndRetrievedPointGiveTheSameSource()
    {
        var found = new ScoredPoint { Id = 1 };
        var read = new RetrievedPoint { Id = 1 };
        Fill(found.Payload);
        Fill(read.Payload);
        var mapper = new QdrantSourceMapper(s_fields);

        const string expected = """returns.md|https://kb.test/returns|Returns|7|Open the portal|owner=null,page=3,place={"shelf":2},public=true,score=0.5,tags=["a","b"]""";
        Assert.Equal(expected, Describe(mapper.Map(found)));
        Assert.Equal(expected, Describe(mapper.Map(read)));
    }

    [Fact]
    public void WithoutOptionsTheIdOfThePointIsUsed()
    {
        var id = Guid.NewGuid();
        var mapper = new QdrantSourceMapper();

        Assert.Equal(["42", id.ToString()], new[] { mapper.Map(new ScoredPoint { Id = 42 }).Id, mapper.Map(new ScoredPoint { Id = id }).Id });
    }

    [Fact]
    public void PointThatCannotBeASourceIsRefusedWithTheField()
    {
        var mapper = new QdrantSourceMapper(s_fields);
        var list = new ScoredPoint { Id = 1 };
        list.Payload["file"] = new[] { "a" };

        Assert.Contains("'file'", Assert.Throws<ArgumentException>(() => mapper.Map(new ScoredPoint { Id = 1 })).Message, StringComparison.Ordinal);
        Assert.Contains("'file'", Assert.Throws<ArgumentException>(() => mapper.Map(list)).Message, StringComparison.Ordinal);
    }

    private async Task<string> DocumentsAsync(string prefix, int revision)
    {
        string collection = prefix + "documents";
        if (!await server.Client.CollectionExistsAsync(collection, Token))
        {
            await server.Client.CreateCollectionAsync(collection, new VectorParams { Size = WordEmbedder.Size, Distance = Distance.Cosine }, cancellationToken: Token);
        }

        var point = new PointStruct { Id = 1, Vectors = (await new WordEmbedder().EmbedAsync("return an item in the portal", Token)).ToArray() };
        Fill(point.Payload);
        point.Payload["revision"] = revision;
        await server.Client.UpsertAsync(collection, [point], wait: true, cancellationToken: Token);
        return collection;
    }

    private async Task<IReadOnlyList<ScoredPoint>> SearchAsync(string collection, string question) =>
        await server.Client.QueryAsync(collection, (await new WordEmbedder().EmbedAsync(question, Token)).ToArray(), limit: 3, cancellationToken: Token);

    private ISemdisCache CreateCache(string prefix, bool storeInQdrant) => SemdisCache.Create("support", c =>
    {
        c.Configure(o =>
        {
            o.SimilarityThreshold = 0.9f;
            o.Sources.Save = SemdisSourceContent.References;
            o.Sources.MetadataFields.Add("page");
        }).UseEmbedder(_ => new WordEmbedder());
        if (storeInQdrant)
        {
            c.UseStore(new QdrantStoreFactory(server.Client, new QdrantStoreOptions { CollectionPrefix = prefix }));
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnswerFromASearchIsFoundWithItsDocumentsUntilOneIsRemoved(bool storeInQdrant)
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        string documents = await DocumentsAsync(prefix, revision: 7);
        ISemdisScopedCache cache = CreateCache(prefix, storeInQdrant).ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "1", RequestContext = "faq" });
        var mapper = new QdrantSourceMapper(s_fields);

        await cache.SetAsync("how do I return an item", new CachedResponse("In the portal.", mapper.MapAll(await SearchAsync(documents, "how do I return an item"))), cancellationToken: Token);
        CacheLookupResult found = await cache.GetAsync("return how do I an item", Token);

        Assert.Equal(CacheMatchKind.Semantic, found.MatchKind);
        Assert.Equal("returns.md|https://kb.test/returns|Returns|7||page=3", Describe(Assert.Single(found.Entry!.Response.Sources)));
        Assert.Equal(1, await cache.RemoveBySourceAsync("returns.md", Token));
        Assert.False((await cache.GetAsync("how do I return an item", Token)).IsHit);
    }

    // The documents go into the prompt and into the cache, and an answer from an old revision is replaced. The prompt has only the text, so the verifier has to notice.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ChatServesTheAnswerWithItsDocumentsUntilOneChanges(bool storeInQdrant)
    {
        server.RequireServer();
        string prefix = server.NewPrefix();
        string documents = await DocumentsAsync(prefix, revision: 7);
        var searched = new AsyncLocal<IReadOnlyList<CachedSource>>();
        var mapper = new QdrantSourceMapper(s_fields);
        var outdated = new OutdatedEntries();
        using var model = new CountingModel();
        using IChatClient client = new ChatClientBuilder(model).UseSemdis(CreateCache(prefix, storeInQdrant), chat => chat
            .UseSingleTenantScope("public", "1")
            .Configure(o =>
            {
                o.Mode = SemdisChatMode.Serve;
                SemdisChatTimeouts t = o.Timeouts; // this is not a test of speed
                t.TotalPreProviderBudget = t.ScopeResolution = t.ExactLookup = t.Embedding = t.SemanticLookup = t.Admission = t.Verifier = TimeSpan.FromSeconds(20);
            })
            .UseSourceProvider((_, _) => new(searched.Value!))
            .UseHitVerifier(new CurrentRevision(searched))
            .AddObserver(outdated)).Build();

        async Task<ChatResponse> AskAsync(string question)
        {
            IReadOnlyList<ScoredPoint> points = await SearchAsync(documents, question);
            searched.Value = mapper.MapAll(points);
            string context = string.Join("\n", points.Select(p => p.Payload["text"].StringValue));
            ChatResponse response = await client.GetResponseAsync([new(ChatRole.System, "Answer from: " + context), new(ChatRole.User, question)], new ChatOptions { Temperature = 0 }, Token);
            while (outdated.Found.TryDequeue(out IChatEntryHandle? entry))
            {
                await entry.RemoveAsync(Token);
            }

            return response;
        }

        await AskAsync("how do I return an item");
        ChatResponse served = await AskAsync("return how do I an item");

        Assert.Equal(("answer 1", 1), (served.Text, model.Calls));
        CitationAnnotation citation = Assert.IsType<CitationAnnotation>(Assert.Single(served.Messages[0].Contents[0].Annotations!));
        Assert.Equal(("returns.md", "https://kb.test/returns", "Returns", null), (citation.FileId, citation.Url?.OriginalString, citation.Title, citation.Snippet));
        Assert.Equal(3, ((JsonElement)Assert.Single(citation.AdditionalProperties!).Value!).GetInt32());

        await DocumentsAsync(prefix, revision: 8);
        Assert.Equal(["answer 2", "answer 3", "answer 3"], new[] { (await AskAsync("how do I return an item")).Text, (await AskAsync("how do I return an item")).Text, (await AskAsync("how do I return an item")).Text });
    }

    private sealed class CurrentRevision(AsyncLocal<IReadOnlyList<CachedSource>> searched) : IChatHitVerifier
    {
        public ValueTask<ChatHitVerdict> VerifyAsync(ChatHitCandidate candidate, CancellationToken cancellationToken) =>
            new(candidate.Sources.All(old => searched.Value!.Any(now => now.Id == old.Id && now.Version == old.Version)) ? ChatHitVerdict.Accept : ChatHitVerdict.Reject("outdated"));
    }

    private sealed class OutdatedEntries : SemdisChatObserverBase
    {
        public Queue<IChatEntryHandle> Found { get; } = new();

        protected override void OnHitRejected(in ChatCacheOutcome outcome)
        {
            if (outcome is { RejectionCode: "outdated", MatchedEntry: { } entry })
            {
                Found.Enqueue(entry);
            }
        }
    }

    private sealed class CountingModel : IChatClient
    {
        public int Calls { get; private set; }

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "answer " + ++Calls)) { FinishReason = ChatFinishReason.Stop });

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(ChatClientMetadata) ? new ChatClientMetadata("test", null, "model") : null;

        public void Dispose()
        {
        }
    }

    /// <summary>Counts words, so a question with its words in another order has the same vector.</summary>
    private sealed class WordEmbedder : IEmbedder
    {
        public const int Size = 16;

        public EmbedderIdentity Identity { get; } = new("words", Size);

        public ValueTask<ReadOnlyMemory<float>> EmbedAsync(string text, CancellationToken cancellationToken = default)
        {
            float[] vector = new float[Size];
            foreach (string word in text.Split(' '))
            {
                vector[word.Sum(c => c) % Size]++;
            }

            return new(vector);
        }
    }
}
