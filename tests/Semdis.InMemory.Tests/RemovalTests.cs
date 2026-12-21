namespace Semdis.InMemory.Tests;

public sealed class RemovalTests
{
    private static CacheEntryOptions Tagged(params string[] tags) => new() { Tags = tags };

    private static CacheEntry Put(InMemoryStore cache, CacheScope scope, string question, params string[] tags) =>
        cache.Store(scope, question, TestData.Answer("answer to " + question), TestData.ReturnVector, tags.Length == 0 ? null : Tagged(tags));

    private static void AssertGone(InMemoryStore cache, CacheScope scope, string question) =>
        Assert.False(cache.FindExact(scope, question).IsHit);

    private static void AssertPresent(InMemoryStore cache, CacheScope scope, string question) =>
        Assert.True(cache.FindExact(scope, question).IsHit);

    [Fact]
    public void Remove_ById_Removes_And_Returns_True_Then_False()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry kept = cache.Store(scope, "kept question", TestData.Answer("kept"), TestData.UnrelatedVector);
        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        long bytesBefore = cache.EstimatedBytes;

        Assert.True(cache.Remove(entry.Id));
        cache.ValidateInvariants();
        Assert.False(cache.Remove(entry.Id));
        cache.ValidateInvariants();

        Assert.Equal(1, cache.Count);
        Assert.Equal(bytesBefore - entry.EstimatedBytes, cache.EstimatedBytes);
        AssertGone(cache, scope, TestData.ReturnQuestion);
        Assert.False(cache.FindSimilar(scope, TestData.ReturnParaphraseVector).IsHit);
        AssertPresent(cache, scope, "kept question");
        Assert.True(cache.Remove(kept.Id));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Remove_ById_Bumps_Scope_Version_Only_When_Removed()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = Put(cache, scope, TestData.ReturnQuestion);
        long before = cache.GetScopeVersion(scope);

        Assert.True(cache.Remove(entry.Id));
        long afterRemove = cache.GetScopeVersion(scope);
        Assert.NotEqual(before, afterRemove);

        Assert.False(cache.Remove(entry.Id));
        Assert.Equal(afterRemove, cache.GetScopeVersion(scope));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Remove_Unknown_Id_Returns_False_And_Does_Not_Bump_Version()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheScope other = TestData.Scope(tenant: "fabrikam");
        Put(cache, scope, TestData.ReturnQuestion);
        long version = cache.GetScopeVersion(scope);
        long otherVersion = cache.GetScopeVersion(other);

        Assert.False(cache.Remove(Guid.NewGuid()));
        Assert.False(cache.Remove(Guid.Empty));

        Assert.Equal(version, cache.GetScopeVersion(scope));
        Assert.Equal(otherVersion, cache.GetScopeVersion(other));
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Remove_ById_Does_Not_Bump_Other_Scope_Versions()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(tenant: "a");
        CacheScope b = TestData.Scope(tenant: "b");
        CacheEntry entry = Put(cache, a, TestData.ReturnQuestion);
        Put(cache, b, TestData.ReturnQuestion);
        long bVersion = cache.GetScopeVersion(b);

        Assert.True(cache.Remove(entry.Id));

        Assert.Equal(bVersion, cache.GetScopeVersion(b));
        AssertPresent(cache, b, TestData.ReturnQuestion);
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveScope_Returns_Count_And_Leaves_Other_Scopes_Untouched()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope target = TestData.Scope(tenant: "target");
        CacheScope other = TestData.Scope(tenant: "other");
        for (int i = 0; i < 5; i++)
        {
            Put(cache, target, "target question " + i);
        }

        for (int i = 0; i < 3; i++)
        {
            Put(cache, other, "other question " + i);
        }

        long otherVersion = cache.GetScopeVersion(other);
        long targetVersion = cache.GetScopeVersion(target);
        long otherBytes = cache.EstimatedBytes;

        int removed = cache.RemoveScope(target);

        Assert.Equal(5, removed);
        Assert.Equal(3, cache.Count);
        Assert.NotEqual(targetVersion, cache.GetScopeVersion(target));
        Assert.Equal(otherVersion, cache.GetScopeVersion(other));
        Assert.True(cache.EstimatedBytes < otherBytes);
        for (int i = 0; i < 5; i++)
        {
            AssertGone(cache, target, "target question " + i);
        }

        Assert.False(cache.FindSimilar(target, TestData.ReturnVector).IsHit);
        for (int i = 0; i < 3; i++)
        {
            AssertPresent(cache, other, "other question " + i);
        }

        Assert.True(cache.FindSimilar(other, TestData.ReturnVector).IsHit);
        cache.ValidateInvariants();

        Assert.Equal(3, cache.RemoveScope(other));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveScope_Unknown_Or_Empty_Scope_Returns_Zero_And_Bumps_Version()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheScope unknown = TestData.Scope(tenant: "never-used");
        Put(cache, scope, TestData.ReturnQuestion);
        long before = cache.GetScopeVersion(unknown);

        Assert.Equal(0, cache.RemoveScope(unknown));

        Assert.NotEqual(before, cache.GetScopeVersion(unknown));
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveScope_Makes_Ids_Unremovable_And_Scope_Reusable()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = Put(cache, scope, TestData.ReturnQuestion);

        Assert.Equal(1, cache.RemoveScope(scope));
        Assert.False(cache.Remove(entry.Id));
        Assert.Equal(0, cache.RemoveScope(scope));

        CacheEntry fresh = Put(cache, scope, TestData.ReturnQuestion);
        Assert.NotEqual(entry.Id, fresh.Id);
        Assert.Equal(1, cache.Count);
        AssertPresent(cache, scope, TestData.ReturnQuestion);
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveScope_Leaves_Other_Scopes_Untouched_For_Semantic_And_Exact_Lookups()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(revision: "kb-1");
        CacheScope b = TestData.Scope(revision: "kb-2");
        cache.Store(a, TestData.ReturnQuestion, TestData.Answer("a"), TestData.ReturnVector);
        cache.Store(b, TestData.ReturnQuestion, TestData.Answer("b"), TestData.ReturnVector);

        Assert.Equal(1, cache.RemoveScope(a));

        CacheLookupResult exact = cache.FindExact(b, TestData.ReturnQuestion);
        Assert.True(exact.IsHit);
        Assert.Equal("b", exact.Entry.Response.Text);
        CacheLookupResult semantic = cache.FindSimilar(b, TestData.ReturnParaphraseVector);
        Assert.True(semantic.IsHit);
        Assert.Equal(CacheMatchKind.Semantic, semantic.MatchKind);
        Assert.Equal("b", semantic.Entry.Response.Text);
        Assert.False(cache.FindSimilar(a, TestData.ReturnParaphraseVector).IsHit);
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveByTag_Only_Affects_Same_Scope_Same_Tag()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(tenant: "a");
        CacheScope b = TestData.Scope(tenant: "b");
        Put(cache, a, "a tagged one", "refunds");
        Put(cache, a, "a tagged two", "refunds", "other");
        Put(cache, a, "a other tag", "shipping");
        Put(cache, a, "a untagged");
        Put(cache, b, "b tagged one", "refunds");
        Put(cache, b, "b tagged two", "refunds");
        long bVersion = cache.GetScopeVersion(b);

        int removed = cache.RemoveByTag(a, "refunds");

        Assert.Equal(2, removed);
        Assert.Equal(4, cache.Count);
        AssertGone(cache, a, "a tagged one");
        AssertGone(cache, a, "a tagged two");
        AssertPresent(cache, a, "a other tag");
        AssertPresent(cache, a, "a untagged");
        AssertPresent(cache, b, "b tagged one");
        AssertPresent(cache, b, "b tagged two");
        Assert.Equal(bVersion, cache.GetScopeVersion(b));
        cache.ValidateInvariants();

        Assert.Equal(2, cache.RemoveByTag(b, "refunds"));
        Assert.Equal(2, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveByTag_Returns_Count_And_Zero_For_Unknown_Tag()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 4; i++)
        {
            Put(cache, scope, "tagged " + i, "group");
        }

        Put(cache, scope, "other", "different");
        long bytes = cache.EstimatedBytes;

        Assert.Equal(0, cache.RemoveByTag(scope, "nope"));
        Assert.Equal(0, cache.RemoveByTag(scope, "GROUP"));
        Assert.Equal(0, cache.RemoveByTag(scope, "grou"));
        Assert.Equal(5, cache.Count);
        Assert.Equal(bytes, cache.EstimatedBytes);
        cache.ValidateInvariants();

        Assert.Equal(4, cache.RemoveByTag(scope, "group"));
        Assert.Equal(0, cache.RemoveByTag(scope, "group"));
        Assert.Equal(1, cache.Count);
        AssertPresent(cache, scope, "other");
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveByTag_Unknown_Tag_Still_Bumps_Version()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, TestData.ReturnQuestion, "x");
        long before = cache.GetScopeVersion(scope);

        Assert.Equal(0, cache.RemoveByTag(scope, "unknown"));

        Assert.NotEqual(before, cache.GetScopeVersion(scope));
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveByTag_Is_Ordinal_Case_Sensitive()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "lower", "tag");
        Put(cache, scope, "upper", "TAG");

        Assert.Equal(1, cache.RemoveByTag(scope, "TAG"));
        AssertPresent(cache, scope, "lower");
        AssertGone(cache, scope, "upper");
        cache.ValidateInvariants();
    }

    [Fact]
    public void RemoveByTag_Removes_Entry_When_Any_Of_Its_Tags_Match_And_Refunds_Bytes()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, "multi", "a", "b", "c");
        Put(cache, scope, "plain");
        long plainBytes = cache.FindExact(scope, "plain").Entry!.EstimatedBytes;

        Assert.Equal(1, cache.RemoveByTag(scope, "b"));

        Assert.Equal(1, cache.Count);
        Assert.Equal(plainBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Tag_Validation_Rejects_Invalid_Tags()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        void Store(IReadOnlyCollection<string> tags) =>
            cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = tags });

        Assert.Throws<ArgumentException>(() => Store([""]));
        Assert.Throws<ArgumentException>(() => Store([" padded"]));
        Assert.Throws<ArgumentException>(() => Store(["padded "]));
        Assert.Throws<ArgumentException>(() => Store(["\tpadded"]));
        Assert.Throws<ArgumentException>(() => Store(["padded\n"]));
        Assert.Throws<ArgumentException>(() => Store(["   "]));
        Assert.Throws<ArgumentException>(() => Store(["ok", string.Empty]));
        Assert.Throws<ArgumentException>(() => Store([new string('x', 129)]));
        Assert.Throws<ArgumentException>(() => Store(Enumerable.Range(0, 17).Select(i => "tag" + i).ToArray()));

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Tag_Validation_Applies_To_TryStore_Too()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        var options = new CacheEntryOptions { Tags = [" bad"] };

        Assert.Throws<ArgumentException>(() => cache.TryStore(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, options));

        Assert.Equal(0, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Tag_Validation_Accepts_Boundary_Tags()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        string longest = new('x', 128);
        string[] sixteen = Enumerable.Range(0, 16).Select(i => "tag" + i).ToArray();

        CacheEntry a = cache.Store(scope, "q1", TestData.ReturnAnswer, TestData.ReturnVector, Tagged(longest));
        CacheEntry b = cache.Store(scope, "q2", TestData.ReturnAnswer, TestData.ReturnVector, Tagged(sixteen));
        CacheEntry c = cache.Store(scope, "q3", TestData.ReturnAnswer, TestData.ReturnVector, Tagged("inner space", "a", "x-y"));

        Assert.Equal([longest], a.Tags);
        Assert.Equal(sixteen, b.Tags);
        Assert.Equal(["inner space", "a", "x-y"], c.Tags);
        Assert.Equal(1, cache.RemoveByTag(scope, longest));
        Assert.Equal(1, cache.RemoveByTag(scope, "inner space"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Tag_Validation_Duplicates_Are_Collapsed_Preserving_First_Seen_Order()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, Tagged("b", "a", "b", "a", "c", "B"));

        Assert.Equal(["b", "a", "c", "B"], entry.Tags);
        Assert.Equal(1, cache.RemoveByTag(scope, "a"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Tag_Validation_Seventeen_Raw_Tags_Collapsing_To_Sixteen_Are_Accepted()
    {
        InMemoryStore cache = TestData.Cache();
        string[] raw = [.. Enumerable.Range(0, 16).Select(i => "tag" + i), "tag0"];

        CacheEntry entry = cache.Store(TestData.Scope(), TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, Tagged(raw));

        Assert.Equal(16, entry.Tags.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Entry_Tags_Are_Empty_When_None_Or_Null_Or_EmptyCollection()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        CacheEntry none = cache.Store(scope, "q1", TestData.ReturnAnswer, TestData.ReturnVector);
        CacheEntry nullTags = cache.Store(scope, "q2", TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = null });
        CacheEntry empty = cache.Store(scope, "q3", TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = [] });

        Assert.NotNull(none.Tags);
        Assert.Empty(none.Tags);
        Assert.Empty(nullTags.Tags);
        Assert.Empty(empty.Tags);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Entry_Tags_Are_A_Copy_Of_The_Callers_Collection()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        var source = new List<string> { "one", "two" };

        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { Tags = source });
        source.Clear();
        source.Add("three");

        Assert.Equal(["one", "two"], entry.Tags);
        Assert.Equal(1, cache.RemoveByTag(scope, "two"));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Entry_Tags_Are_Exposed_Read_Only()
    {
        InMemoryStore cache = TestData.Cache();
        CacheEntry entry = Put(cache, TestData.Scope(), TestData.ReturnQuestion, "one", "two");

        IReadOnlyList<string> tags = entry.Tags;

        Assert.Equal(2, tags.Count);
        Assert.False(tags is IList<string> { IsReadOnly: false } && tags is not Array, "Tags must not be a writable list.");
        Assert.IsNotType<List<string>>(tags);
    }

    [Fact]
    public void Entry_Tags_Cannot_Be_Mutated_Through_A_Cast()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = Put(cache, scope, TestData.ReturnQuestion, "one");

        if (entry.Tags is string[] array)
        {
            array[0] = "hijacked";
        }

        Assert.Equal(["one"], entry.Tags);
        Assert.Equal(1, cache.RemoveByTag(scope, "one"));
    }

    [Fact]
    public void Replace_Replaces_Tags()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry first = Put(cache, scope, TestData.ReturnQuestion, "old", "shared");

        CacheEntry second = Put(cache, scope, TestData.ReturnQuestion, "new");

        Assert.Equal(["new"], second.Tags);
        Assert.Equal(["old", "shared"], first.Tags);
        Assert.Equal(1, cache.Count);
        Assert.Equal(0, cache.RemoveByTag(scope, "old"));
        Assert.Equal(0, cache.RemoveByTag(scope, "shared"));
        AssertPresent(cache, scope, TestData.ReturnQuestion);
        Assert.Equal(1, cache.RemoveByTag(scope, "new"));
        Assert.Equal(0, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Replace_With_No_Tags_Clears_Previous_Tags()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, TestData.ReturnQuestion, "old");

        CacheEntry second = Put(cache, scope, TestData.ReturnQuestion);

        Assert.Empty(second.Tags);
        Assert.Equal(0, cache.RemoveByTag(scope, "old"));
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Replace_Removes_Old_Id_From_ById_Index()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry first = Put(cache, scope, TestData.ReturnQuestion, "t");
        long bytesAfterFirst = cache.EstimatedBytes;

        CacheEntry second = Put(cache, scope, TestData.ReturnQuestion, "t");

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(1, cache.Count);
        Assert.Equal(bytesAfterFirst, cache.EstimatedBytes);
        long version = cache.GetScopeVersion(scope);
        Assert.False(cache.Remove(first.Id));
        Assert.Equal(version, cache.GetScopeVersion(scope));
        AssertPresent(cache, scope, TestData.ReturnQuestion);
        Assert.True(cache.Remove(second.Id));
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Replace_Via_Normalized_Key_Removes_Old_Id()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry first = Put(cache, scope, "How do I return an item?");
        CacheEntry second = Put(cache, scope, "How do  I return an item?");

        Assert.NotEqual(first.Id, second.Id);
        Assert.Equal(1, cache.Count);
        Assert.False(cache.Remove(first.Id));
        Assert.True(cache.Remove(second.Id));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Remove_Same_Question_In_Different_Scopes_Targets_Only_The_Given_Id()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(tenant: "a");
        CacheScope b = TestData.Scope(tenant: "b");
        CacheEntry ea = Put(cache, a, TestData.ReturnQuestion);
        CacheEntry eb = Put(cache, b, TestData.ReturnQuestion);

        Assert.True(cache.Remove(ea.Id));

        AssertGone(cache, a, TestData.ReturnQuestion);
        Assert.Same(eb, cache.FindExact(b, TestData.ReturnQuestion).Entry);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Remove_Swap_Remove_Keeps_Remaining_Entries_Findable()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        var entries = new List<CacheEntry>();
        for (int i = 0; i < 10; i++)
        {
            entries.Add(cache.Store(scope, "question " + i, TestData.Answer("a" + i), TestData.AtCosine(0.5f + (0.04f * i))));
        }

        Assert.True(cache.Remove(entries[0].Id));
        Assert.True(cache.Remove(entries[4].Id));
        Assert.True(cache.Remove(entries[9].Id));
        cache.ValidateInvariants();

        for (int i = 0; i < 10; i++)
        {
            bool expectPresent = i is not (0 or 4 or 9);
            Assert.Equal(expectPresent, cache.FindExact(scope, "question " + i).IsHit);
        }

        Assert.Equal(7, cache.Count);
    }

    [Fact]
    public void Remove_Then_Store_Same_Question_Works()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry first = Put(cache, scope, TestData.ReturnQuestion, "t");
        Assert.True(cache.Remove(first.Id));

        CacheEntry second = Put(cache, scope, TestData.ReturnQuestion, "t");

        Assert.Equal(1, cache.Count);
        Assert.False(cache.Remove(first.Id));
        Assert.True(cache.Remove(second.Id));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Removed_Entry_Does_Not_Affect_Eviction_Queue_Correctness()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        for (int i = 0; i < 50; i++)
        {
            CacheEntry entry = Put(cache, scope, "q" + i, "t");
            Assert.True(cache.Remove(entry.Id));
        }

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Remove_RemoveScope_RemoveByTag_Argument_Checks()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        Assert.Throws<ArgumentNullException>(() => cache.RemoveScope(null!));
        Assert.Throws<ArgumentNullException>(() => cache.RemoveByTag(null!, "tag"));
        Assert.Throws<ArgumentNullException>(() => cache.RemoveByTag(scope, null!));
        Assert.Throws<ArgumentException>(() => cache.RemoveByTag(scope, string.Empty));
        Assert.Throws<ArgumentNullException>(() => cache.GetScopeVersion(null!));
        cache.ValidateInvariants();
    }

    [Fact]
    public void Failed_Argument_Checks_Do_Not_Bump_Version()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        Put(cache, scope, TestData.ReturnQuestion);
        long version = cache.GetScopeVersion(scope);

        Assert.Throws<ArgumentException>(() => cache.RemoveByTag(scope, string.Empty));
        Assert.Throws<ArgumentNullException>(() => cache.RemoveByTag(scope, null!));

        Assert.Equal(version, cache.GetScopeVersion(scope));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void Remove_Operations_Work_On_Entries_With_Ttl()
    {
        var time = new Microsoft.Extensions.Time.Testing.FakeTimeProvider();
        var cache = new InMemoryStore(new InMemoryStoreOptions { SimilarityThreshold = TestData.Threshold, TimeProvider = time });
        CacheScope scope = TestData.Scope();
        CacheEntry entry = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector, new CacheEntryOptions { TimeToLive = TimeSpan.FromMinutes(1), Tags = ["t"] });

        time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, cache.RemoveByTag(scope, "t"));
        Assert.False(cache.Remove(entry.Id));
        Assert.Equal(0, cache.Count);
        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(0, cache.Compact());
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Concurrent_Removals_Keep_Counters_And_Invariants(int seed)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope[] scopes = [TestData.Scope(tenant: "s0"), TestData.Scope(tenant: "s1")];
        const int Workers = 8;
        var ids = new System.Collections.Concurrent.ConcurrentBag<Guid>();
        using var barrier = new Barrier(Workers);
        Task[] tasks = Enumerable.Range(0, Workers).Select(w => Task.Run(() =>
        {
            var rng = new Random(seed * 1000 + w);
            barrier.SignalAndWait();
            for (int i = 0; i < 300; i++)
            {
                CacheScope scope = scopes[rng.Next(scopes.Length)];
                switch (rng.Next(6))
                {
                    case 0:
                    case 1:
                    case 2:
                        CacheEntry e = cache.Store(scope, "q" + rng.Next(40), TestData.ReturnAnswer, TestData.ReturnVector, Tagged("t" + rng.Next(3)));
                        ids.Add(e.Id);
                        break;
                    case 3:
                        if (ids.TryPeek(out Guid id))
                        {
                            cache.Remove(id);
                        }

                        break;
                    case 4:
                        cache.RemoveByTag(scope, "t" + rng.Next(3));
                        break;
                    default:
                        if (rng.Next(10) == 0)
                        {
                            cache.RemoveScope(scope);
                        }

                        break;
                }
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        cache.ValidateInvariants();
        foreach (CacheScope scope in scopes)
        {
            await cache.RemoveScopeAsync(scope, TestContext.Current.CancellationToken);
        }

        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        foreach (Guid id in ids)
        {
            Assert.False(cache.Remove(id));
        }

        cache.ValidateInvariants();
    }

    [Fact]
    public async Task Concurrent_Remove_Of_Same_Id_Succeeds_Exactly_Once()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = Put(cache, scope, TestData.ReturnQuestion);
        const int Workers = 8;
        int successes = 0;
        using var barrier = new Barrier(Workers);
        Task[] tasks = Enumerable.Range(0, Workers).Select(_ => Task.Run(() =>
        {
            barrier.SignalAndWait();
            if (cache.Remove(entry.Id))
            {
                Interlocked.Increment(ref successes);
            }
        })).ToArray();

        await Task.WhenAll(tasks);

        Assert.Equal(1, successes);
        Assert.Equal(0, cache.Count);
        Assert.Equal(0, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Scoped_Remove_Of_Another_Scopes_Entry_Changes_Nothing()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope a = TestData.Scope(tenant: "contoso");
        CacheScope b = TestData.Scope(tenant: "fabrikam");
        Put(cache, a, "kept in a");
        CacheEntry entryB = Put(cache, b, TestData.ReturnQuestion);
        long versionA = cache.GetScopeVersion(a);
        long versionB = cache.GetScopeVersion(b);
        long token = versionB;

        Assert.False(cache.Remove(a, entryB.Id));

        AssertPresent(cache, b, TestData.ReturnQuestion);
        Assert.Equal(versionA, cache.GetScopeVersion(a));
        Assert.Equal(versionB, cache.GetScopeVersion(b));
        Assert.Equal(2, cache.Count);
        StoreResult late = cache.TryStore(b, "late in b", TestData.ReturnAnswer, TestData.UnrelatedVector, new CacheEntryOptions { ExpectedScopeVersion = token });
        Assert.Equal(StoreStatus.Stored, late.Status);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Scoped_Remove_Of_Own_Entry_Removes_It_And_Bumps_Version()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry entry = Put(cache, scope, TestData.ReturnQuestion);
        long before = cache.GetScopeVersion(scope);

        Assert.True(cache.Remove(scope, entry.Id));
        long after = cache.GetScopeVersion(scope);
        Assert.False(cache.Remove(scope, entry.Id));
        Assert.False(cache.Remove(scope, Guid.NewGuid()));

        AssertGone(cache, scope, TestData.ReturnQuestion);
        Assert.NotEqual(before, after);
        Assert.Equal(after, cache.GetScopeVersion(scope));
        Assert.Equal(0, cache.Count);
        Assert.Throws<ArgumentNullException>(() => cache.Remove(null!, entry.Id));
        cache.ValidateInvariants();
    }
}
