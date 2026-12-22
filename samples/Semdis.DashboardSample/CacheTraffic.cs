using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;
using Semdis.DashboardSample.Constants;

namespace Semdis.DashboardSample;

/// <summary>Asks the two plain caches made-up questions until the app stops.</summary>
public class CacheTraffic(ISemdisCacheProvider caches) : BackgroundService
{
    private static readonly SemdisScope s_scope = new()
    {
        TenantId = SampleConstants.Scope.TenantId,
        AuthorizationScope = SampleConstants.Scope.AuthorizationScope,
        KnowledgeRevision = SampleConstants.Scope.KnowledgeRevision,
        RequestContext = SampleConstants.Scope.RequestContext,
    };

    private static readonly CacheEntryOptions s_entry = new() { Tags = [SampleConstants.Traffic.Tag] };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        ISemdisScopedCache faq = caches.GetCache(SampleConstants.Caches.Faq).ForScope(s_scope);
        ISemdisScopedCache search = caches.GetCache(SampleConstants.Caches.Search).ForScope(s_scope);
        while (!stoppingToken.IsCancellationRequested)
        {
            await AskAsync(faq, stoppingToken).ConfigureAwait(false);
            await AskAsync(search, stoppingToken).ConfigureAwait(false);
            if (MadeUpQuestions.OneIn(SampleConstants.Traffic.InvalidateOneIn))
            {
                await search.RemoveByTagAsync(SampleConstants.Traffic.Tag, stoppingToken).ConfigureAwait(false);
            }

            await Task.Delay(MadeUpQuestions.Between(SampleConstants.Traffic.MinDelayMilliseconds, SampleConstants.Traffic.MaxDelayMilliseconds), stoppingToken).ConfigureAwait(false);
        }
    }

    private static async Task AskAsync(ISemdisScopedCache cache, CancellationToken cancellationToken)
    {
        string question = MadeUpQuestions.Next();
        await cache.GetOrCreateAsync(question, question, static (asked, _) => new ValueTask<CachedResponse>(new CachedResponse(MadeUpQuestions.Answer(asked))), s_entry, cancellationToken).ConfigureAwait(false);
    }
}
