using Microsoft.Extensions.AI;
using Semdis;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.InMemory;
using Semdis.Extensions.AI.Options;

ISemdisCache cache = SemdisCache.Create("default", b => b.Configure(o => o.SimilarityThreshold = 0.95f).UseEmbedder(_ => new LetterEmbedder()));
var provider = new FakeChat { Answer = _ => "Refunds are accepted for 90 days." }; // wrong on purpose
var seen = new Recorder();
IChatClient chat = new ChatClientBuilder(provider)
    .UseSemdis(cache, s => s.UseSingleTenantScope("public", "kb-1", "contoso").AddObserver(seen).Configure(o => o.Mode = SemdisChatMode.Serve))
    .Build();
var options = new ChatOptions { Temperature = 0, Instructions = "You answer support questions." };
const string Question = "How long do refunds take?";

await chat.GetResponseAsync(Question, options);
provider.Answer = _ => "Refunds are accepted for 30 days."; // the provider is fixed now
ChatResponse bad = await chat.GetResponseAsync(Question, options);
Guid id = seen.Last.MatchedEntryId!.Value;
Console.WriteLine($"served from cache: \"{bad.Text}\" (provider calls: {provider.Calls}, entry id {id})");
Console.WriteLine($"outcome has a tenant/scope/request-context to invalidate with: {typeof(Semdis.Extensions.AI.Observation.ChatCacheOutcome).GetProperties().Any(p => p.PropertyType == typeof(CacheScope) || p.PropertyType == typeof(SemdisScope) || p.Name.Contains("Fingerprint"))}");

// The operator does what docs/guides/privacy-and-isolation.md says, with every scope field the application owns.
int removedAll = 0;
bool removedById = false;
foreach (string requestContext in new[] { "default", "*", "semdis:serve" })
{
    ISemdisScopedCache handle = cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = requestContext });
    removedAll += await handle.InvalidateScopeAsync();
    removedAll += await handle.RemoveByTagAsync("semdis:serve");
    removedById |= await handle.RemoveAsync(id);
}

ChatResponse after = await chat.GetResponseAsync(Question, options);
Console.WriteLine($"InvalidateScope + RemoveByTag removed {removedAll} entries; RemoveAsync(entryId) = {removedById}");
Console.WriteLine($"after invalidation: \"{after.Text}\" (provider calls: {provider.Calls})");

// Control: the same calls work when the application chose the request context itself (the facade).
ISemdisScopedCache own = cache.ForScope(new SemdisScope { TenantId = "contoso", AuthorizationScope = "public", KnowledgeRevision = "kb-1", RequestContext = "faq:v1" });
await own.SetAsync(Question, new CachedResponse("stale"));
int control = await own.InvalidateScopeAsync();
Console.WriteLine($"control (facade): InvalidateScope removed {control}; lookup hit = {(await own.GetAsync(Question)).IsHit}");

// The only ways out found: a downcast that exists for the in-memory store only (ISemdisStore has no unscoped remove),
// or changing KnowledgeRevision, which drops every answer of the tenant.
var memory = (InMemoryStore)((ISemdisCacheEngine)cache).Store;
Console.WriteLine($"workaround, in-memory only: ((InMemoryStore)engine.Store).Remove(entryId) = {memory.Remove(id)}");

bool reproduced = provider.Calls == 1 && removedAll == 0 && !removedById && after.Text == bad.Text && control == 1;
Console.WriteLine(reproduced ? "RESULT: REPRODUCED" : "RESULT: NOT REPRODUCED");
