# The one-line setup throws with the OpenAI and Ollama embedding generators

**Kind:** defect. **Size:** S. **Engine change:** none (Semdis package only).

**Problem.** `SemdisCache.Create(generator, threshold)` (`src/Semdis/SemdisCache.Create.cs:19`) is the setup the README shows
(`README.md:150`), and it says to pass "any `IEmbeddingGenerator`" (`README.md:33`). With
`GetEmbeddingClient(..).AsIEmbeddingGenerator()` (Microsoft.Extensions.AI.OpenAI 11.1.0) and `OllamaApiClient` (OllamaSharp 5.5.7),
the metadata has a model id and no dimensions, so it throws (`src/Semdis/Embeddings/EmbedderResolver.cs:27`, `:45`):

    Cache 'default': the embedding dimensions are unknown. Set Embedding:Dimensions.

That overload has no configuration and no options callback, so there is nowhere to set `Embedding:Dimensions`.
The XML docs say the metadata "supplies the model id and dimensions", and `docs/extending/embedders.md:49` says startup throws
without them; neither says that the common adapters do not report them.

**Who.** A new user with OpenAI or Ollama, on the first run. DI users hit it at host start unless the settings carry `Dimensions`.

**Run.** `./run.sh` (published preview.2 and current source; no request is sent). Control: `AsIEmbeddingGenerator(1536)` works.

**Proposal.** Keep "never guess". Make the fix visible where the error is:
1. Add `SemdisCache.Create(IEmbeddingGenerator<..> generator, float threshold, int dimensions)`.
2. Change the message to name the model and both fixes: "model 'text-embedding-3-small' does not report its vector size. Pass it to
   SemdisCache.Create(generator, threshold, dimensions) or set Embedding:Dimensions."
3. Say so in the README next to the one-liner.

```csharp
ISemdisCache cache = SemdisCache.Create(
    openai.GetEmbeddingClient("text-embedding-3-small").AsIEmbeddingGenerator(), threshold: 0.9f, dimensions: 1536);
```

`run.sh` compiles this shape as `SemdisCacheSketch.Create` on today's public API.

**Risks.** A wrong number fails on the first embed, not at startup (`MeaiEmbedder` checks the length). One more public overload.
**First step.** The message and one README sentence.
**Not tested.** Azure OpenAI and other adapters; no real embedding call was made.
