namespace Semdis.Extensions.AI.Tests;

/// <summary><c>NearMissFloor</c>: a miss tells how close the cache came, and is still a miss.</summary>
public sealed class NearMissTests
{
    private const string Q = "how do i return an item";

    [Theory]
    [InlineData(SemdisChatMode.Observe)]
    [InlineData(SemdisChatMode.Serve)]
    public async Task A_miss_reports_the_closest_question_above_the_floor_and_stays_a_miss(SemdisChatMode mode)
    {
        using Rig rig = Create(mode, 0.6f);
        await StoreAsync(rig, "farther", 0.7f);
        await StoreAsync(rig, "closest", 0.8f);

        Assert.Equal("answer 1", (await rig.SendAsync(Q)).Text);

        ChatCacheOutcome miss = Assert.Single(rig.Observer.Outcomes);
        Assert.Equal((ChatOutcomeKind.WouldMiss, ChatAdmissionResult.Stored), (miss.Kind, miss.Admission));
        Assert.Equal(0.8f, miss.NearMissSimilarity!.Value, 0.001f);
        Assert.Equal("closest", miss.NearMissQuestion);
        Assert.Null(miss.Similarity);
        Assert.Null(miss.MatchedQuestion);
        Assert.Equal((1, (float?)0.6f), Assert.Single(rig.Store.CandidateCalls));
        Assert.Equal(0.8, Assert.Single(rig.Metrics.Of("semdis.chat.near_miss.similarity")).Value, 0.001);
        Assert.DoesNotContain(rig.Activities.Stopped, activity => activity.TagObjects.Any(tag => tag.Key.Contains("near_miss", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Nothing_is_reported_below_the_floor_for_another_tenant_or_when_there_is_a_hit()
    {
        using Rig rig = Create(SemdisChatMode.Serve, 0.6f);
        await StoreAsync(rig, "too far", 0.5f);
        await StoreAsync(rig, "theirs", 0.8f, "tenant-B");
        await rig.SendAsync(Q);
        await rig.SendAsync("another wording"); // the same vector as the stored answer

        Assert.Equal([ChatOutcomeKind.WouldMiss, ChatOutcomeKind.ServedSemantic], rig.Observer.Outcomes.Select(o => o.Kind));
        Assert.All(rig.Observer.Outcomes, o => Assert.Null(o.NearMissSimilarity));
        Assert.All(rig.Observer.Outcomes, o => Assert.Null(o.NearMissQuestion));
        Assert.Empty(rig.Metrics.Of("semdis.chat.near_miss.similarity"));
    }

    [Fact]
    public async Task By_default_nothing_is_reported_and_the_store_call_is_the_plain_one()
    {
        using Rig rig = Create(SemdisChatMode.Observe, null);
        await StoreAsync(rig, "closest", 0.8f);

        await rig.SendAsync(Q);

        Assert.Null(rig.Observer.Single.NearMissSimilarity);
        Assert.Null(rig.Observer.Single.NearMissQuestion);
        Assert.Equal(1, rig.Store.SimilarCalls);
        Assert.Empty(rig.Store.CandidateCalls);
    }

    private static Rig Create(SemdisChatMode mode, float? floor)
    {
        Rig rig = Rig.Create(o =>
        {
            o.Mode = mode;
            o.NearMissFloor = floor;
            o.CaptureText = true;
        });
        rig.Embedder.FixedVector = [1f, 0f, 0f, 0f, 0f, 0f, 0f, 0f];
        return rig;
    }

    private static async Task StoreAsync(Rig rig, string question, float similarity, string tenant = "tenant-A") =>
        await rig.Store.StoreAsync(
            rig.ScopeFor(question, tenant: tenant), question, new CachedResponse("stored answer"), new[] { similarity, MathF.Sqrt(1f - (similarity * similarity)), 0f, 0f, 0f, 0f, 0f, 0f }, cancellationToken: TestContext.Current.CancellationToken);
}
