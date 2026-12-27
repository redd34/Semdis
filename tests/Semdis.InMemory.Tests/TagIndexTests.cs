using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

/// <summary>The tag index follows every way an entry comes, changes and goes. <c>ValidateInvariants</c> compares it with the entries.</summary>
public sealed class TagIndexTests
{
    private static readonly string[] s_tags = ["a", "b", "c", "A", "ab"];

    private static CacheEntry Put(InMemoryStore cache, CacheScope scope, string question, params string[] tags) =>
        cache.Store(scope, question, TestData.Answer("answer"), TestData.ReturnVector, new CacheEntryOptions { Tags = tags });

    [Fact]
    public void Replace_with_other_tags_moves_the_entry_to_them()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "question", "old", "kept");
        Put(cache, scope, "question", "kept", "new");
        cache.ValidateInvariants();

        Assert.Equal(0, cache.RemoveByTag(scope, "old"));
        Assert.Equal(1, cache.RemoveByTag(scope, "kept"));
        Assert.Equal(0, cache.RemoveByTag(scope, "new"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Tag_given_twice_counts_the_entry_once()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "question", "tag", "tag");
        cache.ValidateInvariants();

        Assert.Equal(1, cache.RemoveByTag(scope, "tag"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Entry_removed_by_id_or_evicted_is_no_longer_found_by_tag()
    {
        InMemoryStore cache = new(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, MaxEntries = 3 });
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 5; i++)
        {
            Put(cache, scope, "question " + i, "tag", "own " + i);
            cache.ValidateInvariants();
        }

        Assert.True(cache.Remove(Put(cache, scope, "question 5", "tag").Id));
        cache.ValidateInvariants();

        Assert.Equal(0, cache.RemoveByTag(scope, "own 0"));
        Assert.Equal(2, cache.RemoveByTag(scope, "tag"));
        Assert.Equal(0, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Expired_entry_leaves_its_tags_when_it_is_swept()
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = new(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, TimeProvider = time });
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "short", TestData.Answer("answer"), TestData.ReturnVector, new CacheEntryOptions { Tags = ["tag"], TimeToLive = TimeSpan.FromMinutes(1) });
        Put(cache, scope, "long", "tag");

        time.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(1, cache.Compact());
        cache.ValidateInvariants();

        Assert.Equal(1, cache.RemoveByTag(scope, "tag"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Cleared_scope_has_no_tags_and_takes_new_ones()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "question", "tag");
        cache.RemoveScope(scope);
        cache.ValidateInvariants();
        Assert.Equal(0, cache.RemoveByTag(scope, "tag"));

        Put(cache, scope, "question", "tag");
        Assert.Equal(1, cache.RemoveByTag(scope, "tag"));
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Random_operations_give_the_same_entries_as_a_plain_list(int seed)
    {
        var random = new Random(seed);
        InMemoryStore cache = TestData.Cache();
        CacheScope[] scopes = [TestData.Scope(tenant: "one"), TestData.Scope(tenant: "two")];
        var model = new List<CacheEntry>();
        for (int step = 0; step < 3_000; step++)
        {
            CacheScope scope = scopes[random.Next(scopes.Length)];
            string tag = s_tags[random.Next(s_tags.Length)];
            switch (random.Next(20))
            {
                case 0:
                    Assert.Equal(model.RemoveAll(entry => entry.Scope == scope && entry.Tags.Contains(tag, StringComparer.Ordinal)), cache.RemoveByTag(scope, tag));
                    break;
                case 1 or 2 or 3 when model.Count > 0:
                    CacheEntry removed = model[random.Next(model.Count)];
                    model.Remove(removed);
                    Assert.True(cache.Remove(removed.Id));
                    break;
                case 4 when random.Next(10) == 0:
                    Assert.Equal(model.RemoveAll(entry => entry.Scope == scope), cache.RemoveScope(scope));
                    break;
                default:
                    string question = "question " + random.Next(60);
                    model.RemoveAll(entry => entry.Scope == scope && entry.Question == question);
                    model.Add(Put(cache, scope, question, random.GetItems(s_tags, random.Next(4))));
                    break;
            }

            cache.ValidateInvariants();
            Assert.Equal(model.Count, cache.Count);
            Assert.All(model, entry => Assert.Same(entry, cache.FindExact(entry.Scope, entry.Question).Entry));
        }
    }
}
