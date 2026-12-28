# Privacy and data isolation

**What this is:** how Semdis keeps one user's cached answers away from another user, what it stores and in what form, and what you must do as the caller. Read it before you put Semdis in front of real users. The short version: Semdis enforces the boundary you give it, but you choose the boundary.

## What a scope is

A scope is the partition an entry belongs to. Every read and every write names one. Two scopes are the same only if **every field is exactly equal**. A lookup never compares text or vectors across scopes, so the same question in another scope is always a miss.

You build a `SemdisScope` with four fields. Semdis adds two more (the embedding model and its dimensions) to make a `CacheScope`.

| Field | Who sets it | What it means | Example |
|---|---|---|---|
| `TenantId` | You | The customer or organisation that owns the data. | `contoso` |
| `AuthorizationScope` | You | The permission boundary the answer was produced under: a role, a group or a permission-set fingerprint. | `role:support-agent` |
| `KnowledgeRevision` | You | The version of the facts behind the answer. Change it when the source data changes, and old answers stop matching. | `kb-2026-12-01` |
| `RequestContext` | You | Anything else that changes the answer: prompt version, feature, language. | `faq-assistant:v3` |
| `EmbeddingModel` | Semdis | The model that made the vectors. Vectors from different models are never compared. | `text-embedding-3-small` |
| `EmbeddingDimensions` | Semdis | The vector size. | `1536` |

In the chat middleware `RequestContext` is a fingerprint of the request (provider, model, instructions, sampling options and more) that Semdis builds for you, so your application cannot rebuild the scope of a chat entry. Types: `src/Semdis.Abstractions/Scoping/SemdisScope.cs` and `CacheScope.cs`. Background: [ADR 0005](../decisions/0005-cache-scope-partitions-and-sha256-fingerprint.md).

## A wrong use that leaks answers

The most common mistake is a scope that is too wide, so two users who should not see each other's answers land in the same partition.

```csharp
// WRONG: the same scope for everybody.
var scope = new SemdisScope
{
    TenantId = "contoso",
    AuthorizationScope = "public",     // but the question below includes account data
    KnowledgeRevision = "kb-1",
    RequestContext = "assistant:v1",
};
```

Alice asks "What is my current balance?" and the answer "Your balance is 4,200 USD" is cached. Bob asks "what's my current balance". It is the same meaning, in the same scope, so Bob is served **Alice's balance**. Semdis did exactly what you told it to.

The same thing happens if `AuthorizationScope` comes from something the caller controls, such as a request header. A user can then claim a role they do not have and read answers cached for that role.

Fix it by deriving the scope from the authenticated identity, and by not caching personal answers at all (see below).

## Before you turn on Serve mode

In Observe the chat middleware never changes an answer. In Serve it returns a cached answer to a user without calling the provider, so a scope that is too wide now shows one user another user's answer. Check these first:

1. **The authorization scope must separate every audience that may get a different answer.** Entries are keyed by tenant, authorization scope, knowledge revision and the request fingerprint. There is no user dimension. Per-user data needs a per-user `AuthorizationScope`, or those requests must bypass.
2. **Answers are cached per question text.** The balance example above is exactly what Serve would do. Never serve personal or stateful questions.
3. **Add a check.** Register a hit verifier, and set `ServeSimilarityThreshold` higher than the cache's own threshold, which was tuned for Observe.
4. **Refusals are cached too.** A refusal that finishes with `Stop` is served like any other answer.
5. **Long questions can collide.** Shared text, such as a pasted document, outweighs the question in the vector. Questions over `MaxSemanticQuestionChars` (512) hit only on an exact match; still, put shared context in a system message or in the instructions, or [select the question](../components/chat-middleware/README.md#context-in-the-user-message-select-the-question).
6. **Anyone who can ask can write.** The first answer in a scope is served to everyone in that scope. A user who gets the model to say something false with an innocent-looking question plants that answer for the others. Keep scopes narrow, set a time to live, and use a verifier where that matters.

Details: [Serve mode](../components/chat-middleware/README.md#serve-mode).

## Removing cached answers

### Erase a tenant

`RemoveTenantAsync` removes every cached answer of a tenant from one cache, over all its scopes. It also reaches the answers that the chat middleware wrote. An answer that `GetOrCreateAsync` is computing when you call it is not stored afterwards.

```csharp
int removed = 0;
foreach (string name in caches.Names)   // caches is the ISemdisCacheProvider
{
    removed += await caches.GetCache(name).RemoveTenantAsync("contoso", cancellationToken);
}
```

- **Every store in this repository supports it.** A store of your own throws `NotSupportedException` until you add it.
- **The first call after an upgrade can also delete entries of other tenants.** An entry that an earlier version wrote to a database does not say whose it is. Every call deletes all such entries, whoever they belong to, because keeping one could mean keeping an answer of the tenant. The other tenants only lose cached answers, which are computed again.
- **Upgrade every instance first.** An instance of an earlier version does not know about the removal, so it can still store an answer of the tenant afterwards. If you called it while one was running, call it again when the last one has stopped.
- **PostgreSQL needs two new columns in a table of an earlier version.** The store adds them by itself if it may; otherwise the call fails with the statement to run, and nothing is removed. See [removing a tenant](../extending/storage-providers.md#removing-a-tenant).
- **In memory, call it in every process.** Each process has its own in-memory cache. A database is shared, so one call is enough.
- **With a database it reads the whole cache** to find the entries of the tenant. It is not a call for the path of a request.
- **Pass the id exactly as your scopes have it.** If you [key your tenant ids](#hide-tenant-ids-from-someone-who-reads-the-database), pass the keyed id. `0` means that nothing was found, and that is also the answer to a wrong id.
- **A chat request that has only just begun can still be stored.** The chat middleware refuses a late answer once it has read the scope version, which it does right after your scope resolver. In Observe mode, the default, the model call starts at the same time as the resolver. To be sure, stop the traffic of the tenant first, or call it again when those requests have ended.
- **Answers you compute yourself** and store with `SetAsync` after the call are stored, unless you pass the scope version you read before you computed them ([late-write protection](../components/abstractions/README.md#late-write-protection-in-practice)).
- **If it throws, call it again.** A part of the answers can be gone and the rest can still be read. Entries can also stay in the database without anyone being able to read them.
- It does not reach copies outside the cache, such as your logs, your provider's or the backups of your database. A restored backup brings the answers back. The tenant id itself can stay in the memory of the process until it restarts.
- There is no such call for one user. Give personal answers a scope of their own, or do not cache them.

The reasons are in [ADR 0032](../decisions/0032-erasing-a-tenant-refuses-first-and-deletes-after.md).

### Remove single answers or a scope

How you remove an entry depends on who wrote it.

**Entries you wrote through the cache API** (`ForScope(scope)`): you know the scope, so use `RemoveAsync(entryId)`, `RemoveByTagAsync(tag)` or `InvalidateScopeAsync()` on that handle. Each works inside that one scope.

**Entries the chat middleware wrote:** those three calls do not reach them, because you cannot rebuild their scope. You can:

1. **Remove one entry** with the handle on the outcome: `MatchedEntry` (the entry a hit matched) or `StoredEntry` (the entry this request stored), then `RemoveAsync`. See [removing a cached answer](../components/chat-middleware/README.md#removing-a-cached-answer) for how to keep the handle.
2. **Stop serving old answers** by changing `KnowledgeRevision`, or those over an age with [`MaxServedAge`](../components/chat-middleware/README.md#the-age-of-a-served-answer). Nothing is deleted: the old entries stay until they are evicted or expire.
3. **Limit how long entries live** with `EntryTimeToLive`.

The limits, plainly:

- A handle lives in the process that created it. It cannot be saved for later, and after a restart it is gone, while entries in PostgreSQL remain.
- It removes one entry. Other entries can hold the same text.
- To remove everything of a tenant, use [`RemoveTenantAsync`](#erase-a-tenant).

## What is stored, and how

Where the data lives depends on the store. Semdis encrypts nothing itself.

- **In-memory store:** everything stays in your process. Semdis writes nothing to disk and sends nothing over a network.
- **PostgreSQL store:** questions, answers, tags and vectors are written to your database **in plain text** and sent over the connection you configure. Encryption in transit and at rest is the job of your connection string (`SSL Mode=VerifyFull`) and your database. Entries have no expiry unless you set one, and they are in your database backups: leave the cache tables out of backups, or an entry you erased comes back on restore.
- **Your embedding provider** receives the question text, if the embedding generator calls a remote service.

| What | Stored as | Notes |
|---|---|---|
| The question text | Plain text | Needed for exact matching. |
| The cached answer text | Plain text | Returned on a hit. |
| Tags | Plain text | Used to remove groups of entries. A tag the cache adds for a source holds an unkeyed hash of its id. |
| Sources of the answer | Plain text | Only when `Sources:Save` is set, and only the parts it names. See [below](#sources-of-answers). |
| The vector | Floats | An embedding can leak some meaning of the text. Treat it like the text. |
| The scope | In memory: plain strings on the entry. A database store: only the fingerprints below | Four strings plus the model and dimensions. |
| The tenant | In memory: plain text. A database store that can erase a tenant: a SHA-256 hash of the tenant id | Also **unkeyed**, and easier to guess than the scope fingerprint, because it covers one value only. The hash of an erased tenant stays in the database with its version. |
| Token usage of the answer | Two numbers | Only when you set it. |
| Scope fingerprint | SHA-256 hash | An **unkeyed** hash: anyone who can read it can try guesses. A low-entropy value such as a tenant id `1` or `acme` can be recovered by guessing. Do not treat the fingerprint as secret. You can [key the fields yourself](#hide-tenant-ids-from-someone-who-reads-the-database). |

Logs, metrics and traces do not include question text, vectors, credentials, tenant ids or fingerprint values by default. If you set `CaptureText = true` in the chat options, a truncated question is added to the outcome, one activity tag and a debug log. After a hit, the outcome also carries the cached question that matched (`MatchedQuestion`), and after a miss with `NearMissFloor` set the closest one (`NearMissQuestion`): an earlier request from the same scope, so possibly another user's words. Semdis puts these on the outcome only. `CaptureReviewSamples = true` adds both questions and both answers of a semantic would-hit in Observe mode, also on the outcome only (`Review`). Leave `CaptureText` off in production, and turn `CaptureReviewSamples` on only while you collect samples in a place that is protected like the cache. Details: [telemetry](../components/telemetry/README.md) and [chat middleware](../components/chat-middleware/README.md).

## Hide tenant ids from someone who reads the database

A database store holds the fingerprint of a scope and a hash of the tenant id, not the fields. But anyone who can read a fingerprint can test guesses against it. If that matters to you, key the tenant id before you give it to Semdis. The scope fields are opaque strings, so Semdis does not need to know:

```csharp
using System.Security.Cryptography;
using System.Text;
using Semdis.Abstractions.Scoping;

public sealed class KeyedScopes(byte[] key)   // 32 random bytes from your secret store, used for nothing else
{
    public SemdisScope For(string tenantId, string authorizationScope) => new()
    {
        TenantId = Keyed(tenantId),
        AuthorizationScope = Keyed(authorizationScope),
        KnowledgeRevision = "kb-2026-12-01",
        RequestContext = "faq-assistant:v3",
    };

    private string Keyed(string value) =>
        Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(value)));
}
```

In the chat middleware, do the same in your scope resolver, with the values you pass to `ChatScopeResolution.Resolved`.

- **It protects** the scope fields from someone who can read the database or a backup but does not have the key. The fingerprint covers all fields together, and the hash of the tenant covers only that id, so for the database it is enough to key the tenant id. Key the others too if they are easy to guess and you do not want them as plain text in the memory of the process.
- **It does not protect** questions, answers, tags, sources or vectors, which may name the tenant. It also does not hide which entries belong together, or anything from someone who has the key.
- **Remove a tenant by its keyed id.** `RemoveTenantAsync(Keyed(tenantId))` finds its answers. The plain id finds nothing and returns `0`.
- **Use the same key in every process** that shares the store. Processes with different keys do not see each other's entries, and an invalidation in one does not reach the entries of the other.

> **Warning:** a new key means a cold cache. Every scope gets a new fingerprint, so no old entry matches again, and Semdis cannot tell you. The same is true when you start to use a key.

**The old data stays in the database**, with the old fingerprints. If you had no key before, they can still be guessed. What removes it:

- **Entries with a time to live:** `CompactAsync`, after they expire. Expiry alone deletes nothing in a database store, so turn on [`AddSweeper()`](../components/hosting-and-di/README.md#removing-expired-entries-on-a-timer) or call it on a schedule.
- **Entries without a time to live:** they stay for good, unless you remove them. If you can still build the old scope, call `InvalidateScopeAsync` on it. That does not reach [chat entries](#removing-cached-answers).
- **The fingerprints themselves:** neither of the two is enough. A database store also keeps a small version or state record for a scope, with its fingerprint, and never deletes it. `InvalidateScopeAsync` even writes one. To remove every old fingerprint, clear the whole cache, entries and versions or states together, while no process uses it. A version or state that is deleted while the cache is in use [can make removed answers readable again](../extending/storage-providers.md#the-stores-built-on-semdisstorebase). If you give the cache a new name when you change the key, you can clear the old one as soon as no process uses the old name. Old backups keep the fingerprints too.

Semdis has no key of its own, on purpose: it would have to keep and change the key for you, and a change would lose every entry. [ADR 0027](../decisions/0027-semdis-does-not-key-the-scope-fingerprint.md) has the reasons and what would make us look again.

## Sources of answers

A cache can save the documents an answer came from ([settings](../components/configuration/README.md#semdissourceoptions-sources)). By default it saves none.

- **A list of documents says that they exist.** Everyone who shares the scope can see it. Put people who may read different documents in different scopes (`AuthorizationScope`). With `ShareConcurrentMisses`, people who ask the same question at the same moment also get the sources that are not saved.
- **Metadata is dropped unless you name the field**, so a payload cannot bring in a field you did not think of. A field you name is saved with everything nested in it. Name as few as you need.
- **Save the least that works.** `Passages` puts text of your documents in one more place, with its own backups.
- **The limits stop floods.** They do not stop a small passage that is wrong or was planted. Against that: keep scopes narrow, refuse documents you do not trust with an `ISourcePolicy`, compare `CachedSource.Version` with the current version before you use a hit, and remove a bad document's answers with `RemoveBySourceAsync`.
- **In chat, the citations of the model are saved too**, with the text it quoted when `Save` is `Passages`. Documents your application adds come back to everyone who gets the cached answer.
- **`RemoveBySourceAsync` works in one scope**, and finds only entries written with `AllowRemovalBySource` on. Call it for each scope that may have used the document. It does not reach chat answers: [compare versions](source-caching.md#when-a-document-changes) there.

## What metrics and the dashboard show

[Cache metrics](../components/telemetry/README.md#cache-metrics) and the [dashboard](../components/dashboard/README.md) are off until you turn them on. They hold numbers and a few names:

| Shown | Never shown |
|---|---|
| Cache names | Questions and answers |
| Counts, times, sizes and limits | Vectors |
| Exception type names, such as `TimeoutException` | Exception messages and stack traces |
| Chat outcomes, bypass reasons, and the model id of the answer | Tenant ids, authorization scopes and scope fingerprints |
| On the dashboard: Semdis and .NET versions, processor architecture, process memory | Entry tags, connection strings, settings and the machine name |

Three things to know:

- **Cache names and custom bypass reasons are your own text**, and they are shown as they are. Do not put a customer's name in them.
- **Traffic numbers say something too.** A cache per customer would show how busy each customer is.
- **By default the dashboard answers only in Development, on your own machine.** If you open it further, add `RequireAuthorization()`: behind a reverse proxy on the same machine every visitor looks local. See [who may see it](../components/dashboard/README.md#who-may-see-it).

## Recommendations

1. **Derive the scope from the authenticated identity on the server.** Never take `TenantId` or `AuthorizationScope` from the request body or a header the user controls.
2. **Make `AuthorizationScope` as narrow as the answer needs.** If the answer depends on who is asking, put that in the scope. If it can differ per person, use a per-user value.
3. **Do not cache answers that contain personal data** unless the scope is per user. Use the chat bypass rules or a separate cache name for such traffic.
4. **Always set `KnowledgeRevision`.** Change it when your data changes. To delete entries, see [removing cached answers](#removing-cached-answers).
5. **Keep `CaptureText` off.**
6. **Use a dedicated cache name for Observe mode.** Observe writes real entries, tagged `semdis:observe`. If you later switch a cache to Serve, the entries it already holds are served to users, so keep Observe traffic you do not want served in a separate cache.
7. **Do not share one process cache across trust boundaries.** A process owns its cache, and a bug anywhere in the process can read it.
8. **Tell us about problems.** See [SECURITY.md](https://github.com/redd34/Semdis/blob/main/SECURITY.md) for private reporting.

## Related

- [Overview](../overview/README.md)
- [ADR 0027: Semdis does not key the scope fingerprint](../decisions/0027-semdis-does-not-key-the-scope-fingerprint.md)
- [Abstractions: scoping types](../components/abstractions/README.md)
- [Chat middleware](../components/chat-middleware/README.md)
- [Dashboard](../components/dashboard/README.md)
- [Guides index](README.md)
