# Defect: an answer cached by the chat middleware cannot be removed as the docs say

`./run.sh` caches an answer through `UseSemdis`, then tries to remove it. Design page: `design.html`.

## Problem
`docs/guides/privacy-and-isolation.md` (Recommendations, item 4) says to remove entries with `RemoveByTagAsync` or `InvalidateScopeAsync`.
Both are bound to one exact scope. For chat entries `RequestContext` is a SHA-256 fingerprint of model, system prompt and options
(`Runtime/ChatProbeRunner.cs:86-92`), which is not on `ChatCacheOutcome` or on the served response. So an app cannot build the scope:
a bad answer cannot be taken back (no "thumbs down"), and the only tags are `semdis:observe` / `semdis:serve` (`Runtime/ObserveSession.cs:391`).

## Who it affects
Serve-mode users who need to drop a wrong answer, or erase data. Bumping `KnowledgeRevision` stops serving old entries but does not delete them.
From reading the code, not run: with PostgreSQL there is no size limit and no default TTL, so those rows stay.

## Control
An entry stored through the cache API is removed by tag (1 removed). With a recorded fingerprint, `InvalidateScopeAsync` removes the chat entry (1 removed),
so tenant, permission scope and revision in the repro are right and only the fingerprint is missing.

## Workarounds today
Wrap `IChatRequestFingerprinter` (or `ISemdisCache.ForScope`) and persist every value seen; or, in memory only, cast to `InMemoryStore` and call the store-wide `Remove(Guid)`.

## Proposal
1. Put the handle on the outcome and the served response (additive):
```csharp
public SemdisScope? Scope { get; init; }        // ChatCacheOutcome
public Guid? StoredEntryId { get; init; }
await cache.ForScope(outcome.Scope!).RemoveAsync(outcome.MatchedEntryId!.Value);
```
2. Let the app tag and time-limit chat entries per request:
```csharp
public interface IChatEntryPolicy
{
    CacheEntryOptions Shape(ChatRequestView request, CacheEntryOptions defaults); // add Tags, shorten TimeToLive
}
```
3. Later, decide on a tenant-wide `RemoveByTagAsync` in the store contract (needs an engine decision; not part of step 1 or 2).

LiteLLM offers per-request `ttl`, `no-cache` and `no-store`; Semdis chat has one `EntryTimeToLive` per cache.

Smallest first step: correct the guide, then add `Scope` to `ChatCacheOutcome`.

## Risks
`Scope` carries tenant ids into observers: keep it out of metric and trace tags.

## Not tested
PostgreSQL, streaming.
