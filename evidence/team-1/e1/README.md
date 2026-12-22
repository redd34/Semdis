# Defect: a wrong answer cached by the chat middleware cannot be invalidated

Run `./run.sh`.

In Serve mode a bad answer keeps being served. `InvalidateScopeAsync`, `RemoveByTagAsync` and `RemoveAsync(entryId)` all need the
full scope, and in chat traffic `RequestContext` is a per-request SHA-256 fingerprint the application never sees.
Default time to live is none.

- The scope is built with `RequestContext = p.Fingerprint.Value`: `src/Semdis.Extensions.AI/Runtime/ChatProbeRunner.cs` (`CoreAsync`, the `new SemdisScope` block).
- `ChatCacheOutcome` has `MatchedEntryId` but no scope: `src/Semdis.Extensions.AI/Observation/ChatCacheOutcome.cs:35`.
- The docs promise the opposite: `docs/components/chat-middleware/README.md:122` ("separate scope fields so a scope can be invalidated on its own")
  and `docs/guides/privacy-and-isolation.md:80` ("remove entries with `RemoveByTagAsync` or `InvalidateScopeAsync`").

Workarounds, stated fairly: change `KnowledgeRevision` (drops everything, old rows stay until evicted or forever in PostgreSQL);
downcast to `InMemoryStore.Remove(Guid)` (in-memory only); or wrap `IChatRequestFingerprinter` and persist every fingerprint yourself.

## Proposal

No engine change. Give the application the handle it needs:

```csharp
public sealed record ChatCacheOutcome
{
    public CacheScope? Scope { get; init; }       // the bound scope of this request; never logged or tagged
    public Guid? AdmittedEntryId { get; init; }   // next to MatchedEntryId
}

// "that answer was wrong"
await ((ISemdisCacheEngine)cache).Store.RemoveAsync(outcome.Scope!, outcome.MatchedEntryId!.Value);
```

Follow-up that needs a store contract change: remove by tenant, or by tenant and knowledge revision (erasure requests).
