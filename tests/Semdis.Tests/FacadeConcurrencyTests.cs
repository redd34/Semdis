using Semdis.Testing.SampleProvider;

namespace Semdis.Tests;

/// <summary>
/// Many callers share one cache across several scopes, with the in-memory store and with the asynchronous sample provider. Concurrent
/// identical misses may each call the factory, unless <see cref="SemdisCacheOptions.ShareConcurrentMisses"/> is on, so each test runs with and
/// without it. Only what is promised in both is asserted: no exception, no answer from another scope, and no answer computed before an
/// invalidation is readable after it.
/// </summary>
public sealed class FacadeConcurrencyTests
{
    private const int Tenants = 4;
    private const int Workers = 16;
    private const int OperationsPerWorker = 200;
    private const string Tag = "faq";
    private static readonly TimeSpan s_deadline = TimeSpan.FromSeconds(30);
    private static readonly string[] s_questions =
    [
        "how do I return an item",
        "where is my order",
        "can I change my address",
        "do you ship abroad",
        "what is the warranty",
        "how do I reset my password",
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Parallel_Callers_Across_Scopes_Never_Get_Another_Scopes_Answer(bool sampleProvider, bool shareMisses)
    {
        using var generator = new FakeEmbeddingGenerator();
        ISemdisCache cache = NewCache(generator, sampleProvider, shareMisses);

        // A fixed mix of every operation on every scope from every worker, so a failure replays the same way.
        async Task Work(int worker)
        {
            for (int i = 0; i < OperationsPerWorker; i++)
            {
                int tenant = (worker + i) % Tenants;
                string question = s_questions[((worker * 7) + i) % s_questions.Length];
                ISemdisScopedCache handle = cache.ForScope(ScopeOf(tenant));
                switch ((worker + (i * 3)) % 5)
                {
                    case 0:
                        AssertOwn(tenant, (await handle.GetOrCreateAsync(question, tenant, (t, _) => new ValueTask<CachedResponse>(AnswerFor(t, question)), cancellationToken: Ct)).Text);
                        break;
                    case 1:
                        AssertOwn(tenant, (await handle.GetAsync(question, Ct)).Entry?.Response.Text);
                        break;
                    case 2:
                        await handle.SetAsync(question, AnswerFor(tenant, question), new CacheEntryOptions { Tags = [Tag] }, Ct);
                        break;
                    case 3:
                        await handle.RemoveByTagAsync(Tag, Ct);
                        break;
                    default:
                        await handle.InvalidateScopeAsync(Ct);
                        break;
                }
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Workers).Select(worker => Task.Run(() => Work(worker), Ct))).WaitAsync(s_deadline, Ct);

        for (int tenant = 0; tenant < Tenants; tenant++)
        {
            foreach (string question in s_questions)
            {
                AssertOwn(tenant, (await cache.ForScope(ScopeOf(tenant)).GetAsync(question, Ct)).Entry?.Response.Text);
            }
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task Answers_Computed_Before_An_Invalidation_Are_Not_Readable_After_It(bool sampleProvider, bool shareMisses)
    {
        using var generator = new FakeEmbeddingGenerator();
        ISemdisCache cache = NewCache(generator, sampleProvider, shareMisses);

        // Every scope at once: each starts one miss per question, invalidates while all the answers are being computed, then releases them.
        async Task RaceOneScope(int tenant)
        {
            ISemdisScopedCache handle = cache.ForScope(ScopeOf(tenant));
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var allEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int entered = 0;
            async ValueTask<CachedResponse> Compute(string question, CancellationToken ct)
            {
                if (Interlocked.Increment(ref entered) == s_questions.Length)
                {
                    allEntered.SetResult();
                }

                await release.Task.WaitAsync(ct);
                return AnswerFor(tenant, question);
            }

            Task<CachedResponse>[] calls = [.. s_questions.Select(question => handle.GetOrCreateAsync(question, question, Compute, cancellationToken: Ct).AsTask())];
            await allEntered.Task.WaitAsync(s_deadline, Ct);
            await handle.InvalidateScopeAsync(Ct);
            release.SetResult();

            CachedResponse[] answers = await Task.WhenAll(calls).WaitAsync(s_deadline, Ct);

            Assert.All(answers, answer => AssertOwn(tenant, answer.Text));
            foreach (string question in s_questions)
            {
                Assert.False((await handle.GetAsync(question, Ct)).IsHit);
            }
        }

        await Task.WhenAll(Enumerable.Range(0, Tenants).Select(tenant => Task.Run(() => RaceOneScope(tenant), Ct)));
    }

    private static ISemdisCache NewCache(FakeEmbeddingGenerator generator, bool sampleProvider, bool shareMisses) => SemdisCache.Create("faq", b =>
    {
        b.Configure(o => { o.SimilarityThreshold = 0.9f; o.ShareConcurrentMisses = shareMisses; }).UseEmbeddingGenerator(generator);
        if (sampleProvider)
        {
            b.UseStore(new SampleStoreFactory());
        }
    });

    private static SemdisScope ScopeOf(int tenant) => CoverageHelpers.Scope with { TenantId = "tenant-" + tenant };

    private static CachedResponse AnswerFor(int tenant, string question) => new("tenant-" + tenant + ": " + question);

    // A miss (null) is always allowed; a hit must be this tenant's own answer.
    private static void AssertOwn(int tenant, string? answer)
    {
        if (answer is not null)
        {
            Assert.StartsWith("tenant-" + tenant + ": ", answer, StringComparison.Ordinal);
        }
    }
}
