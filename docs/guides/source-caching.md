# Caching the sources of answers

**What this is:** how to cache where an answer came from, for applications that answer from documents (RAG). It covers what to save, answers with citations in the chat middleware, documents you search for yourself (with Qdrant as the example), a rule of your own, and what to do when a document changes.

Semdis saves **references to your documents, not the documents**. By default it saves nothing, and the chat middleware does not cache an answer with citations.

## Choose what to save

Set `Sources:Save` for each cache. Start with the least that your application shows to its users.

**Only which documents.** Enough to load them yourself, and to remove answers by document.

```json
{ "Semdis": { "Caches": { "support": { "SimilarityThreshold": 0.9, "Sources": { "Save": "Ids" } } } } }
```

**References.** Also the link, the title, the places in the answer that cite the document, and the metadata fields you name.

```json
{ "Semdis": { "Caches": { "support": { "SimilarityThreshold": 0.9, "Sources": { "Save": "References", "MetadataFields": [ "page" ] } } } } }
```

**Passages.** Also the text that was used. It is stored in plain text in one more place.

```json
{ "Semdis": { "Caches": { "support": { "SimilarityThreshold": 0.9, "Sources": { "Save": "Passages", "MetadataFields": [ "page" ], "MaxPassageChars": 1000 } } } } }
```

**Nothing**, which is the default.

```json
{ "Semdis": { "Caches": { "support": { "SimilarityThreshold": 0.9, "Sources": { "Save": "None" } } } } }
```

The limits and every other setting are in the [configuration reference](../components/configuration/README.md#semdissourceoptions-sources). An answer over a limit is not cached. Nothing is cut short, and the caller still gets the answer.

**Upgrade every instance of your application before you set `Save`.** An older version that shares the database cannot read all of the new entries.

## Chat answers with citations

When the model's answer has citations (`CitationAnnotation`), there is nothing more to do: a cache that saves sources keeps them, for normal and streamed answers, and a served answer has them again.

| In a served answer | Comes from |
|---|---|
| `FileId`, or `Url` for a source without a file id | the id of the source. With `Ids`, Semdis goes by its form: a web address is a `Url` |
| `Url`, `Title`, `AnnotatedRegions` | `References` and `Passages` |
| `Snippet` | `Passages` |
| `AdditionalProperties` | the metadata fields you named, as `JsonElement` |
| `RawRepresentation` | the `CachedSource` itself, for example for its `Version` |

- **An answer is cached with all of its citations, or not at all.** It is refused with the code `unsupported_citation` when an annotation is not a citation, names neither a file nor a link, or points outside the answer, and when there are more than 64 sources. Some clients cite a document that was sent inside the prompt by its title only; those answers are not cached.
- **Different snippets count as different sources.** An answer that quotes one document in 25 places can be over `MaxSources` (20). Raise it, up to 64.
- **The tool name and additional properties of the model's citations are not saved.** Add what you need yourself, as below.
- **If you turn `Save` off later**, chat answers that were saved with sources are not served any more (`sources_missing`). The next answer the provider gives to such a question replaces the old entry.
- **A response with several messages keeps no citations.** Positions in one message are not positions in the whole answer, so its citations count as unsupported. The default admission policy does not cache such a response at all.
- Requests with tools, such as a hosted file search, still bypass the cache.

## Documents you search for yourself

If your application searches and puts the results into the prompt, the model may not cite them. `UseSourceProvider` adds them to each answer before it is cached.

This example takes the documents from Qdrant. `QdrantSourceMapper` is in the package `Semdis.Storage.Qdrant` and works with every store. For another type, write an `ICachedSourceMapper<T>`.

```csharp
var mapper = new QdrantSourceMapper(new QdrantSourceMapperOptions
{
    IdField = "file",          // the id of the document, not of the point: a document can have many points
    UriField = "link",
    TitleField = "title",
    VersionField = "revision",
    PassageField = "text",
});
var searched = new AsyncLocal<IReadOnlyList<CachedSource>>();

IChatClient client = new ChatClientBuilder(model)
    .UseSemdis(cache, chat => chat
        .Configure(o => o.Mode = SemdisChatMode.Serve)    // the default only observes, and always calls the model
        .UseSingleTenantScope("public", "kb-1")
        .UseSourceProvider((context, cancellationToken) => new(searched.Value ?? [])))
    .Build();

IReadOnlyList<ScoredPoint> points = await qdrant.QueryAsync("documents", vector, limit: 3);
searched.Value = mapper.MapAll(points);
string documents = string.Join("\n", searched.Value.Select(s => $"[{s.Id}, version {s.Version}] {s.Passage}"));
ChatResponse response = await client.GetResponseAsync(
    [new(ChatRole.System, "Answer from: " + documents), new(ChatRole.User, question)],
    new ChatOptions { Temperature = 0 });
```

- **Every other payload field becomes metadata**, and only the fields in `MetadataFields` are saved.
- **Your values win** over a citation of the same id; the places in the answer are taken from the citation. If you give several passages of one document, a citation goes to the passage that contains its snippet, or stays a source of its own when that is not clear.
- **The provider serves all requests.** Read the request's documents inside the call, as the `AsyncLocal` does here. Set it in the method that calls the chat client: a value set in another `async` method is gone when that method returns.
- **It shares `Timeouts:Admission` (100 ms) with the write.** Return what you already have. If it fails or is too slow, the answer is not cached; the caller still gets it.
- **A served answer returns these documents as citations too**, without a place in the answer when the model did not cite them.
- **Write the id and version of each document into the prompt**, as here. A system message is part of what must match, so a reworded question is a hit only when your search gives the same documents for it, in the same order. With the text alone, a copy of it in another file is the same prompt, and the answer comes back with the documents of whoever asked first.
- **Who may read a document belongs in the scope.** One public scope is right only when everyone may see every document. Otherwise use a scope resolver with an `AuthorizationScope`.
- The mapper is experimental, like the store. The compiler asks you to accept that with `<NoWarn>$(NoWarn);SEMDIS001</NoWarn>` in your project file.

## A rule of your own

`UseSourcePolicy` decides last, before each write. This one keeps out answers from documents that nobody reviewed. It is part of `samples/Semdis.Sample`.

```csharp
public class TrustedSourcesOnly : ISourcePolicy
{
    /// <inheritdoc/>
    public SourceDecision Evaluate(SourcePolicyContext context) =>
        context.Sources.All(source => source.Id.StartsWith("kb/", StringComparison.Ordinal))
            ? SourceDecision.Accept
            : SourceDecision.Reject("not_reviewed");
}
```

```csharp
services.AddSemdis(configuration.GetSection("Semdis"))
    .AddCache("support", c => c.UseSourcePolicy(_ => new TrustedSourcesOnly()));
```

The chat outcome then has `Admission = RejectedByPolicy` and `AdmissionCode = "not_reviewed"`.

## When a document changes

| You use | Do this |
|---|---|
| The cache itself | `await cache.RemoveBySourceAsync("returns.md")` removes every answer of the scope that used the document |
| The chat middleware | Compare versions in a [hit verifier](../components/chat-middleware/README.md#the-hit-verifier), or give the scope a new knowledge revision |

**`RemoveBySourceAsync` does not reach chat answers.** It works in one scope, and the scope of a chat answer also holds a hash of the prompt and the options, which the middleware does not show. The verifier sees the sources of the cached answer:

```csharp
public class CurrentVersion(IDocumentVersions documents) : ChatHitVerifierBase
{
    protected override async ValueTask<ChatHitVerdict> VerifyCoreAsync(ChatHitCandidate candidate, CancellationToken cancellationToken)
    {
        foreach (CachedSource source in candidate.Sources)
        {
            if (await documents.CurrentVersionAsync(source.Id, cancellationToken) != source.Version)
            {
                return Reject("outdated");
            }
        }

        return Accept();
    }
}
```

`IDocumentVersions` stands for your own lookup. A rejected entry stays, and the fresh answer does not replace it, so [remove it through its handle](../components/chat-middleware/README.md#removing-a-cached-answer): `outcome.MatchedEntry` in `OnHitRejected`.

## What the limits do not stop

Limits stop a flood of sources. They do not stop one small passage that is wrong or was planted. Read [sources of answers](privacy-and-isolation.md#sources-of-answers) in the privacy guide before you save sources in a cache that several people share.

## Related

- [Configuration: sources](../components/configuration/README.md#semdissourceoptions-sources)
- [Chat middleware](../components/chat-middleware/README.md)
- [ADR 0025: what is saved](../decisions/0025-saving-sources-is-set-per-cache-and-guarded-in-one-place.md)
- [ADR 0026: citations in chat](../decisions/0026-a-chat-answer-is-cached-with-all-its-citations-or-not-at-all.md)
