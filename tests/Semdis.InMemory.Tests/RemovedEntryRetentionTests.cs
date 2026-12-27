using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

namespace Semdis.InMemory.Tests;

/// <summary>A removed entry's question, answer and vector must become collectable at once, without waiting for <c>Compact</c>.</summary>
public sealed class RemovedEntryRetentionTests
{
    private const int Writes = 100;
    private const string Tag = "faq";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Replace_ReleasesTheOldEntries(bool expires) =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires), expectedCount: 1, cache => Fill(cache, _ => TestData.ReturnQuestion));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Evict_ReleasesTheVictims(bool expires) =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires, maxEntries: 10), expectedCount: 10, cache => Fill(cache, Question));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemoveScope_ReleasesItsEntries(bool expires) =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires), expectedCount: 0, cache =>
        {
            WeakReference[] entries = Fill(cache, Question);
            Assert.Equal(Writes, cache.RemoveScope(TestData.Scope()));
            return entries;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RemoveByTag_ReleasesItsEntries(bool expires) =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires), expectedCount: 0, cache =>
        {
            WeakReference[] entries = Fill(cache, Question);
            Assert.Equal(Writes, cache.RemoveByTag(TestData.Scope(), Tag));
            return entries;
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Remove_ReleasesTheEntry(bool expires) =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires), expectedCount: Writes - 1, cache =>
        {
            WeakReference[] entries = Fill(cache, Question);
            Assert.True(cache.Remove(((CacheEntry)entries[0].Target!).Id));
            return entries;
        });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void RemoveByAnotherTag_ReleasesEntries_HoweverManyShareATag(int entriesPerTag) =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires: false), expectedCount: 0, cache =>
        {
            WeakReference[] entries = Fill(cache, Question, i => [Tag, "group " + (i / entriesPerTag)]);
            Assert.Equal(Writes, cache.RemoveByTag(TestData.Scope(), Tag));
            return entries;
        });

    [Fact]
    public void Replace_WithoutTheTag_ReleasesTheEntriesThatHadIt() =>
        AssertOnlyLiveEntriesAreReachable(NewCache(expires: false), expectedCount: Writes, cache =>
        {
            WeakReference[] old = Fill(cache, Question);
            return [.. old, .. Fill(cache, Question, i => ["other " + i])];
        });

    private static InMemoryStore NewCache(bool expires, int? maxEntries = null) =>
        new(new InMemoryStoreOptions
        {
            SimilarityThreshold = TestData.Threshold,
            MaxEntries = maxEntries,
            TimeToLive = expires ? TimeSpan.FromHours(1) : null,
        });

    private static string Question(int i) => "question " + i;

    [SuppressMessage("Critical Code Smell", "S1215:GC.Collect should not be called", Justification = "Reachability after a collection is what these tests check.")]
    private static void AssertOnlyLiveEntriesAreReachable(InMemoryStore cache, int expectedCount, Func<InMemoryStore, WeakReference[]> act)
    {
        WeakReference[] entries = Run(cache, act);

        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();

        Assert.Equal(expectedCount, cache.Count);
        Assert.Equal(expectedCount, entries.Count(entry => entry.IsAlive));
        cache.ValidateInvariants(); // also keeps the cache itself alive until here
    }

    // Not inlined, so no local of the action keeps an entry alive while the caller collects.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] Run(InMemoryStore cache, Func<InMemoryStore, WeakReference[]> act) => act(cache);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference[] Fill(InMemoryStore cache, Func<int, string> question, Func<int, string[]>? tags = null)
    {
        var entries = new WeakReference[Writes];
        for (int i = 0; i < Writes; i++)
        {
            entries[i] = new WeakReference(cache.Store(TestData.Scope(), question(i), TestData.Answer("answer " + i), TestData.ReturnVector, new CacheEntryOptions { Tags = tags?.Invoke(i) ?? [Tag] }));
        }

        return entries;
    }
}
