using Semdis;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.Quickstart;
using Semdis.Quickstart.Constants;

// The five quickstart lines (no API key needed): a cache, a scope, one stored answer, then a reworded question.
ISemdisCache cache = SemdisCache.Create(new ToyEmbedder(), threshold: QuickstartConstants.Demo.Threshold);
ISemdisScopedCache faq = cache.ForScope(new SemdisScope { TenantId = QuickstartConstants.Scope.TenantId, AuthorizationScope = QuickstartConstants.Scope.AuthorizationScope, KnowledgeRevision = QuickstartConstants.Scope.KnowledgeRevision, RequestContext = QuickstartConstants.Scope.RequestContext });
await faq.GetOrCreateAsync(QuickstartConstants.Demo.Question, _ => new ValueTask<CachedResponse>(new CachedResponse(QuickstartConstants.Demo.Answer))).ConfigureAwait(false);
CacheLookupResult hit = await faq.GetAsync(QuickstartConstants.Demo.Reworded).ConfigureAwait(false);
Console.WriteLine(QuickstartConstants.Demo.ResultFormat, hit.MatchKind, hit.Similarity, hit.Entry?.Response.Text);
