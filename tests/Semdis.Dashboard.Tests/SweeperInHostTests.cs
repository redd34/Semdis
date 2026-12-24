using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Results;
using Semdis.Abstractions.Scoping;

namespace Semdis.Dashboard.Tests;

/// <summary><c>AddSweeper()</c> in a real .NET host, which this project has. The other sweeper tests are in Semdis.Tests.</summary>
public sealed class SweeperInHostTests
{
    [Fact(Timeout = 30_000)]
    public async Task The_Host_Starts_The_Sweeper_Before_Any_Use_Of_The_Cache()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        var time = new FakeTimeProvider();
        await using DashboardApp app = await DashboardApp.StartAsync(cacheName: "sweeper-in-host", services: s => s
            .AddSingleton<TimeProvider>(time)
            .AddSemdis().AddSweeper(o => o.Interval = TimeSpan.FromMinutes(1)));
        time.Advance(TimeSpan.FromSeconds(30)); // half an interval that only counts if the timer already runs

        var cache = (SemdisCache)app.Services.GetRequiredKeyedService<ISemdisCache>("sweeper-in-host");
        await cache.ForScope(new SemdisScope { TenantId = "t", AuthorizationScope = "a", KnowledgeRevision = "k", RequestContext = "r" })
            .SetAsync("question", new CachedResponse("answer"), new CacheEntryOptions { TimeToLive = TimeSpan.FromSeconds(1) }, ct);
        time.Advance(TimeSpan.FromSeconds(30));

        while ((await cache.Store.GetStatsAsync(ct)).EntryCount > 0)
        {
            await Task.Yield();
        }

        Assert.Equal(0, (await cache.Store.GetStatsAsync(ct)).EntryCount);
    }
}
