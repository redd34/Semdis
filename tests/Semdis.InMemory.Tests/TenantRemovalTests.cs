namespace Semdis.InMemory.Tests;

/// <summary>What the conformance kit cannot see of <see cref="InMemoryStore.RemoveTenant"/>: its accounting, and a write that is making its scope at that moment.</summary>
public sealed class TenantRemovalTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void Removal_Frees_The_Memory_And_The_Share_Of_The_Tenant_And_Compares_Ids_Exactly()
    {
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = 100, MaxTenantShare = 0.5 });
        foreach (string revision in new[] { "kb-1", "kb-2", "kb-3" })
        {
            cache.Store(TestData.Scope(revision: revision), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = ["returns"] });
        }

        CacheEntry other = cache.Store(TestData.Scope(tenant: "Contoso"), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Equal(3, cache.RemoveTenant("contoso"));

        Assert.Equal((1, other.EstimatedBytes, 1), (cache.Count, cache.EstimatedBytes, cache.TrackedTenantCount));
        Assert.Equal(0, cache.RemoveTenant("contoso"));
        Assert.Throws<ArgumentException>("tenantId", () => cache.RemoveTenant(" "));
        Assert.Throws<ArgumentException>("tenantId", () => cache.RemoveTenant("\ud800"));
        cache.ValidateInvariants();
    }

    // The write has passed the check of its token and is about to publish the partition of a new scope when the removal starts.
    // The removal must wait for it and then find that partition.
    [Fact]
    public async Task Write_That_Is_Making_Its_Scope_When_The_Removal_Starts_Does_Not_Survive()
    {
        var factory = new PausingIndexFactory();
        InMemoryStore cache = TestData.Cache(components: new InMemoryStoreComponents { VectorIndexFactory = factory });
        CacheScope scope = TestData.Scope();
        var options = new CacheEntryOptions { ExpectedScopeVersion = await cache.GetScopeVersionAsync(scope, Ct) };

        Task write = Task.Run(() => cache.TryStore(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, options), Ct);
        await factory.Creating.Task.WaitAsync(s_timeout, Ct);
        Task removal = Task.Run(() => cache.RemoveTenant(scope.TenantId), Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(50), Ct); // so that the removal is under way; the result holds without it
        Assert.False(removal.IsCompleted);
        factory.Resume.Set();
        await Task.WhenAll(write, removal).WaitAsync(s_timeout, Ct);

        Assert.Equal(0, cache.Count);
        Assert.Equal(StoreStatus.RejectedStaleScope, (await cache.TryStoreAsync(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, options, Ct)).Status);
        cache.ValidateInvariants();
    }

    /// <summary>Waits in <see cref="Create"/>, which the store calls while it makes a partition.</summary>
    private sealed class PausingIndexFactory : IVectorIndexFactory
    {
        private readonly FlatVectorIndexFactory _inner = new();

        public TaskCompletionSource Creating { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ManualResetEventSlim Resume { get; } = new();

        public IVectorIndex Create(int dimensions)
        {
            Creating.TrySetResult();
            Assert.True(Resume.Wait(s_timeout));
            return _inner.Create(dimensions);
        }
    }
}
