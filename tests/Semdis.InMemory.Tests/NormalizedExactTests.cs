using Microsoft.Extensions.Time.Testing;

namespace Semdis.InMemory.Tests;

public sealed class NormalizedExactTests
{
    private const string Cafe = "café";
    private const string CafeDecomposed = "café";

    [Fact]
    public void Count_And_EstimatedBytes_Start_At_Zero()
    {
        InMemoryStore cache = TestData.Cache();

        Assert.Equal(0, cache.Count);
        Assert.Equal(0L, cache.EstimatedBytes);
    }

    [Theory]
    [InlineData("  How do I return an item?")]
    [InlineData("How do I return an item?   ")]
    [InlineData("How   do  I   return an   item?")]
    [InlineData("How\tdo I return\tan item?")]
    [InlineData("How do I return an item?")]
    [InlineData("How do I return an　item?")]
    [InlineData(" 　How do I return an item?　 ")]
    public void Normalized_Default_Matches_Whitespace_Variants(string variant)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        CacheLookupResult result = cache.FindExact(scope, variant);

        Assert.True(result.IsHit);
        Assert.Same(stored, result.Entry);
        Assert.Equal(CacheMatchKind.Exact, result.MatchKind);
        Assert.Equal(1f, result.Similarity);
    }

    [Theory]
    [InlineData("if x:\r\n    y()\r\nz()")]
    [InlineData("if x:\r    y()\rz()")]
    [InlineData("if x:\u2028    y()\u2029z()")]
    [InlineData("if x:\u0085    y()\u0085z()")]
    [InlineData("if x: \t\n    y()\u00A0\nz()")]
    [InlineData("\n  \nif x:\n    y()\nz()\n\n")]
    public void Normalized_Default_Matches_Multi_Line_Variants(string variant)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, "if x:\n    y()\nz()", TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, variant).Entry);
    }

    [Fact]
    public void Normalized_Default_Matches_Composed_Store_Decomposed_Find()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, $"Is the {Cafe} open?", TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, $"Is the {CafeDecomposed} open?").Entry);
        Assert.Same(stored, cache.FindExact(scope, $"  Is  the {CafeDecomposed}   open?").Entry);
    }

    [Fact]
    public void Normalized_Default_Matches_Decomposed_Store_Composed_Find()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, $"Is the {CafeDecomposed} open?", TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, $"Is the {Cafe} open?").Entry);
        Assert.Same(stored, cache.FindExact(scope, $"Is the {CafeDecomposed} open?").Entry);
        Assert.Equal($"Is the {CafeDecomposed} open?", stored.Question);
    }

    [Theory]
    [InlineData("how do i return an item?")]
    [InlineData("HOW DO I RETURN AN ITEM?")]
    [InlineData("  how do I return an item?")]
    public void Normalized_Default_Case_Differences_Miss(string variant)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        ExactLookupTests.AssertMiss(cache.FindExact(scope, variant));
    }

    [Theory]
    [InlineData("a b", "ab")]
    [InlineData("ab", "a b")]
    [InlineData("cafe", "café")]
    [InlineData("café", "cafe")]
    [InlineData("How do I return an item?", "How do I return an item")]
    [InlineData("How do I return an item", "How do I return an item?")]
    [InlineData("How do I return an item?", "How do I\nreturn an item?")]
    [InlineData("for x in y:\n    a(x)\n    b()", "for x in y:\n    a(x)\nb()")]
    [InlineData("a:\n  b: 1\nc: 2", "a:\n  b: 1\n  c: 2")]
    [InlineData("    a()\nb()", "a()\nb()")]
    [InlineData("x = 'a  b'\nprint(x)", "x = 'a b'\nprint(x)")]
    [InlineData("a\nb", "a\n\nb")]
    public void Normalized_Keeps_Distinct_Questions_Apart(string stored, string queried)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, stored, TestData.ReturnAnswer, TestData.ReturnVector);

        ExactLookupTests.AssertMiss(cache.FindExact(scope, queried));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, $"  {queried}  "));
    }

    [Fact]
    public void Normalized_Distinct_Questions_Coexist()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        CacheEntry spaced = cache.Store(scope, "a b", TestData.Answer("spaced"), TestData.ReturnVector);
        CacheEntry joined = cache.Store(scope, "ab", TestData.Answer("joined"), TestData.ReturnVector);

        Assert.Equal(2, cache.Count);
        Assert.Same(spaced, cache.FindExact(scope, " a   b ").Entry);
        Assert.Same(joined, cache.FindExact(scope, "ab").Entry);
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData("how do i return an item?")]
    [InlineData("HOW DO I RETURN AN ITEM?")]
    [InlineData("  How   DO i Return\tan ITEM? ")]
    public void NormalizedIgnoreCase_Matches_Case_Variants(string variant)
    {
        InMemoryStore cache = TestData.Cache(exactMatch: ExactMatchMode.NormalizedIgnoreCase);
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, variant).Entry);
    }

    [Fact]
    public void NormalizedIgnoreCase_Still_Normalizes_Unicode_And_Keeps_Distinct_Apart()
    {
        InMemoryStore cache = TestData.Cache(exactMatch: ExactMatchMode.NormalizedIgnoreCase);
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, $"Is the {Cafe} open?", TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, $"IS THE {CafeDecomposed.ToUpperInvariant()} OPEN?").Entry);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "Is the cafe open?"));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, $"Is the {Cafe} open"));
    }

    [Fact]
    public void NormalizedIgnoreCase_Replacement_Across_Case_Keeps_Count_One_And_Latest_Text()
    {
        InMemoryStore cache = TestData.Cache(exactMatch: ExactMatchMode.NormalizedIgnoreCase);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, "How do I return an item?", TestData.Answer("first"), TestData.ReturnVector);

        StoreResult second = cache.TryStore(scope, "HOW DO I RETURN AN ITEM?", TestData.Answer("second"), TestData.ReturnVector);

        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.Equal(1, cache.Count);
        CacheLookupResult hit = cache.FindExact(scope, "how do i return an item?");
        Assert.Same(second.Entry, hit.Entry);
        Assert.Equal("HOW DO I RETURN AN ITEM?", hit.Entry!.Question);
        Assert.Equal("second", hit.Entry.Response.Text);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Ordinal_Mode_Is_Phase0_Behaviour()
    {
        InMemoryStore cache = TestData.Cache(exactMatch: ExactMatchMode.Ordinal);
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, " How  do I return an item? ", TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, " How  do I return an item? ").Entry);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "How do I return an item?"));
        ExactLookupTests.AssertMiss(cache.FindExact(scope, " how  do I return an item? "));

        CacheEntry decomposed = cache.Store(scope, CafeDecomposed, TestData.Answer("d"), TestData.ReturnVector);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, Cafe));
        Assert.Same(decomposed, cache.FindExact(scope, CafeDecomposed).Entry);

        // Distinct whitespace variants are distinct entries.
        cache.Store(scope, "How do I return an item?", TestData.Answer("clean"), TestData.ReturnVector);
        Assert.Equal(3, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Original_Question_Text_Is_Preserved_On_Entry()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        string messy = "  How   do I\treturn an item?\n";

        CacheEntry stored = cache.Store(scope, messy, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Equal(messy, stored.Question);
        Assert.Equal(messy, cache.FindExact(scope, "How do I return an item?").Entry!.Question);
        Assert.Equal(messy, cache.FindSimilar(scope, TestData.ReturnVector).Entry!.Question);
    }

    [Fact]
    public void Replacement_Uses_Canonical_Key_And_Keeps_Latest_Original_Text()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        StoreResult first = cache.TryStore(scope, TestData.ReturnQuestion, TestData.Answer("first"), TestData.ReturnVector);

        StoreResult second = cache.TryStore(scope, "  How do   I return an item?\t", TestData.Answer("second"), TestData.ReturnVector);

        Assert.Equal(StoreStatus.Stored, first.Status);
        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.Equal(1, cache.Count);
        CacheLookupResult hit = cache.FindExact(scope, TestData.ReturnQuestion);
        Assert.Same(second.Entry, hit.Entry);
        Assert.Equal("  How do   I return an item?\t", hit.Entry!.Question);
        Assert.Equal("second", hit.Entry.Response.Text);
        Assert.Equal(second.EstimatedBytes, cache.EstimatedBytes);
        cache.ValidateInvariants();
    }

    [Fact]
    public void Replacement_Across_Unicode_Forms_Keeps_Count_One()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, Cafe, TestData.Answer("a"), TestData.ReturnVector);

        StoreResult second = cache.TryStore(scope, CafeDecomposed, TestData.Answer("b"), TestData.ReturnVector);

        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.Equal(1, cache.Count);
        Assert.Equal(CafeDecomposed, cache.FindExact(scope, Cafe).Entry!.Question);
        cache.ValidateInvariants();
    }

    [Theory]
    [InlineData("   ")]
    [InlineData("\t\n")]
    [InlineData(" ")]
    [InlineData("　  ")]
    public void WhiteSpaceOnly_Question_Throws_In_Normalized_Modes(string question)
    {
        foreach (ExactMatchMode mode in new[] { ExactMatchMode.Normalized, ExactMatchMode.NormalizedIgnoreCase })
        {
            InMemoryStore cache = TestData.Cache(exactMatch: mode);
            CacheScope scope = TestData.Scope();

            // Unknown scope.
            Assert.Throws<ArgumentException>(() => cache.FindExact(scope, question));
            Assert.Throws<ArgumentException>(() => cache.Store(scope, question, TestData.ReturnAnswer, TestData.ReturnVector));
            Assert.Throws<ArgumentException>(() => cache.TryStore(scope, question, TestData.ReturnAnswer, TestData.ReturnVector));
            Assert.Equal(0, cache.Count);

            // Known scope.
            cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
            Assert.Throws<ArgumentException>(() => cache.FindExact(scope, question));
            Assert.Equal(1, cache.Count);
            cache.ValidateInvariants();
        }
    }

    [Fact]
    public void WhiteSpaceOnly_Question_Is_Allowed_In_Ordinal_Mode()
    {
        InMemoryStore cache = TestData.Cache(exactMatch: ExactMatchMode.Ordinal);
        CacheScope scope = TestData.Scope();

        CacheEntry stored = cache.Store(scope, "   ", TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, "   ").Entry);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, "  "));
    }

    [Fact]
    public void Empty_Question_Throws_In_Every_Mode()
    {
        foreach (ExactMatchMode mode in Enum.GetValues<ExactMatchMode>())
        {
            InMemoryStore cache = TestData.Cache(exactMatch: mode);
            CacheScope scope = TestData.Scope();

            Assert.Throws<ArgumentException>(() => cache.Store(scope, string.Empty, TestData.ReturnAnswer, TestData.ReturnVector));
            Assert.Throws<ArgumentException>(() => cache.FindExact(scope, string.Empty));
        }
    }

    [Fact]
    public void Over_512_Char_Messy_Question_Uses_Pooled_Path_And_Matches()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        string clean = string.Join(' ', Enumerable.Repeat("word", 150)); // 749 chars
        Assert.True(clean.Length > InMemoryConstants.Buffers.StackBufferLength);
        CacheEntry stored = cache.Store(scope, clean, TestData.ReturnAnswer, TestData.ReturnVector);

        string messy = "  " + clean.Replace(" ", "  ", StringComparison.Ordinal) + "\t\n";
        string messyNbsp = clean.Replace(" ", " ", StringComparison.Ordinal);
        string decomposed = string.Join(' ', Enumerable.Repeat(CafeDecomposed, 200));
        CacheEntry storedAccent = cache.Store(scope, string.Join(' ', Enumerable.Repeat(Cafe, 200)), TestData.Answer("accent"), TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, messy).Entry);
        Assert.Same(stored, cache.FindExact(scope, messyNbsp).Entry);
        Assert.Same(storedAccent, cache.FindExact(scope, " " + decomposed + " ").Entry);
        ExactLookupTests.AssertMiss(cache.FindExact(scope, messy + "x"));
        Assert.Throws<ArgumentException>(() => cache.FindExact(scope, new string(' ', 2000)));
    }

    [Fact]
    public void Exactly_512_Char_Messy_Question_Matches()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        string clean = new string('x', 511);
        CacheEntry stored = cache.Store(scope, clean, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scope, clean + " ").Entry);
        Assert.Same(stored, cache.FindExact(scope, " " + clean).Entry);
    }

    [Fact]
    public void Semantic_Path_Is_Unaffected_By_Mode()
    {
        foreach (ExactMatchMode mode in Enum.GetValues<ExactMatchMode>())
        {
            InMemoryStore cache = TestData.Cache(exactMatch: mode);
            CacheScope scope = TestData.Scope();
            CacheEntry stored = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

            CacheLookupResult result = cache.FindSimilar(scope, TestData.ReturnParaphraseVector);

            Assert.Same(stored, result.Entry);
            Assert.Equal(CacheMatchKind.Semantic, result.MatchKind);
            Assert.True(result.Similarity >= TestData.Threshold);
            ExactLookupTests.AssertMiss(cache.FindSimilar(scope, TestData.UnrelatedVector));
        }
    }

    [Fact]
    public void Exact_Match_Is_Scoped()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scopeA = TestData.Scope(tenant: "a");
        CacheScope scopeB = TestData.Scope(tenant: "b");
        CacheScope scopeC = TestData.Scope(revision: "kb-other");
        CacheEntry stored = cache.Store(scopeA, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Same(stored, cache.FindExact(scopeA, "  How do I   return an item? ").Entry);
        ExactLookupTests.AssertMiss(cache.FindExact(scopeB, "  How do I   return an item? "));
        ExactLookupTests.AssertMiss(cache.FindExact(scopeC, TestData.ReturnQuestion));
    }

    [Fact]
    public void Same_Canonical_Question_In_Two_Scopes_Is_Two_Entries()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scopeA = TestData.Scope(tenant: "a");
        CacheScope scopeB = TestData.Scope(tenant: "b");
        cache.Store(scopeA, TestData.ReturnQuestion, TestData.Answer("A"), TestData.ReturnVector);
        cache.Store(scopeB, " How do I return  an item? ", TestData.Answer("B"), TestData.ReturnVector);

        Assert.Equal(2, cache.Count);
        Assert.Equal("A", cache.FindExact(scopeA, TestData.ReturnQuestion).Entry!.Response.Text);
        Assert.Equal("B", cache.FindExact(scopeB, TestData.ReturnQuestion).Entry!.Response.Text);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(200)]
    [InlineData(512)]
    public void Lookups_Allocate_Zero_Bytes_Messy_NonCanonical_Up_To_512(int length)
    {
        FakeTimeProvider time = new();
        InMemoryStore cache = new(new InMemoryStoreOptions
        {
            SimilarityThreshold = TestData.Threshold,
            TimeProvider = time,
            TimeToLive = TimeSpan.FromHours(1),
        });
        CacheScope scope = TestData.Scope();

        string clean = BuildCleanQuestion(length - 4);
        string messy = "  " + clean.Replace(" ", "  ", StringComparison.Ordinal) + "\t";
        messy = messy.Length > length ? "  " + clean + "\t " : messy;
        messy = messy[..Math.Min(messy.Length, length)];
        if (messy.Length > 0 && messy[^1] != ' ' && messy[^1] != '\t')
        {
            messy = messy[..^1] + " ";
        }

        Assert.True(messy.Length <= InMemoryConstants.Buffers.StackBufferLength);
        Assert.False(QuestionKey.IsCanonical(messy));
        string key = QuestionKey.Canonicalize(messy);
        CacheEntry stored = cache.Store(scope, key, TestData.ReturnAnswer, TestData.ReturnVector);
        string missing = messy.TrimEnd() + "!  ";
        if (missing.Length > InMemoryConstants.Buffers.StackBufferLength)
        {
            missing = missing[1..];
        }

        Assert.False(QuestionKey.IsCanonical(missing));
        CacheScope otherScope = TestData.Scope(tenant: "other");

        for (int i = 0; i < 100; i++)
        {
            Assert.True(cache.FindExact(scope, messy).IsHit);
            Assert.False(cache.FindExact(scope, missing).IsHit);
            Assert.False(cache.FindExact(otherScope, messy).IsHit);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult hit = cache.FindExact(scope, messy);
        CacheLookupResult miss = cache.FindExact(scope, missing);
        CacheLookupResult otherScopeMiss = cache.FindExact(otherScope, messy);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Same(stored, hit.Entry);
        Assert.False(miss.IsHit);
        Assert.False(otherScopeMiss.IsHit);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void Lookups_Allocate_Zero_Bytes_Messy_IgnoreCase()
    {
        InMemoryStore cache = TestData.Cache(exactMatch: ExactMatchMode.NormalizedIgnoreCase);
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);
        const string Messy = "  HOW  do I\treturn an item?  ";

        for (int i = 0; i < 100; i++)
        {
            Assert.True(cache.FindExact(scope, Messy).IsHit);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult hit = cache.FindExact(scope, Messy);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(hit.IsHit);
        Assert.Equal(0, allocated);
    }

    [Theory]
    [InlineData("", true)]
    [InlineData("a", true)]
    [InlineData("a b", true)]
    [InlineData("How do I return an item?", true)]
    [InlineData(" a", false)]
    [InlineData("a ", false)]
    [InlineData("a  b", false)]
    [InlineData("a\tb", false)]
    [InlineData("a\nb", true)]
    [InlineData("  a\n\n\tb  c\nd", true)]
    [InlineData("a\tb\nc", true)]
    [InlineData("a\r\nb", false)]
    [InlineData("a\u2028b", false)]
    [InlineData("a \nb", false)]
    [InlineData("a\n \nb", false)]
    [InlineData("\na", false)]
    [InlineData("  \na\nb", false)]
    [InlineData("a\nb\n", false)]
    [InlineData("  a\tb", false)]
    [InlineData("a\ncafe\u0301", false)]
    [InlineData("a b", false)]
    [InlineData("a　b", false)]
    [InlineData(" ", false)]
    [InlineData("café", true)]
    [InlineData("café", false)]
    [InlineData("日本語", true)]
    public void QuestionKey_IsCanonical(string text, bool expected)
    {
        Assert.Equal(expected, QuestionKey.IsCanonical(text));
    }

    [Theory]
    [InlineData("a", "a")]
    [InlineData("  a  ", "a")]
    [InlineData("a   b", "a b")]
    [InlineData("a\t\n\r b", "a\n\n b")]
    [InlineData("a\t\r b", "a\n b")]
    [InlineData(" \n\n  a  b \r\n\r\n\tc \n ", "  a  b\n\n\tc")]
    [InlineData("a\u00A0\ncafe\u0301", "a\ncaf\u00E9")]
    [InlineData("\r\n  a  b  \r\n", "a b")]
    [InlineData("a 　b", "a b")]
    [InlineData("   ", "")]
    [InlineData(" ", "")]
    [InlineData("café au  lait", "café au lait")]
    [InlineData("café", "café")]
    public void QuestionKey_Canonicalize(string text, string expected)
    {
        string result = QuestionKey.Canonicalize(text);

        Assert.Equal(expected, result);
        Assert.True(QuestionKey.IsCanonical(result));
        Assert.Equal(result, QuestionKey.Canonicalize(result));
    }

    [Fact]
    public void QuestionKey_Canonicalize_Reuses_Canonical_Instance()
    {
        string text = new("How do I return an item?".AsSpan());

        Assert.Same(text, QuestionKey.Canonicalize(text));
    }

    [Theory]
    [InlineData("  a   b  ", "a b")]
    [InlineData("café  x", "café x")]
    [InlineData("\t", "")]
    [InlineData("\n  a \r\n  cafe\u0301  \n", "  a\n  caf\u00E9")]
    public void QuestionKey_CanonicalizeInto_Matches_Canonicalize(string text, string expected)
    {
        Span<char> buffer = stackalloc char[InMemoryConstants.Buffers.StackBufferLength];

        int length = QuestionKey.CanonicalizeInto(text, buffer);

        Assert.Equal(expected, buffer[..length].ToString());
        Assert.Equal(QuestionKey.Canonicalize(text), buffer[..length].ToString());

        // In place: the source and the destination are the same memory.
        text.CopyTo(buffer);
        Assert.Equal(expected, buffer[..QuestionKey.CanonicalizeInto(buffer[..text.Length], buffer)].ToString());
    }

    [Fact]
    public void QuestionKey_Methods_Agree_And_Are_Idempotent_On_Random_Text()
    {
        const string Alphabet = "ab \t\r\n\u0085\u2028\u2029\u00A0\u2000e\u0301";
        var random = new Random(20261222);
        for (int i = 0; i < 20_000; i++)
        {
            string text = new([.. Enumerable.Range(0, random.Next(1, 12)).Select(_ => Alphabet[random.Next(Alphabet.Length)])]);

            string canonical = QuestionKey.Canonicalize(text);
            char[] buffer = text.ToCharArray();
            int length = QuestionKey.CanonicalizeInto(buffer, buffer);

            Assert.Equal(canonical, new string(buffer, 0, length));
            Assert.Equal(canonical, QuestionKey.Canonicalize(canonical));
            Assert.True(QuestionKey.IsCanonical(canonical), text);
            Assert.Equal(text == canonical, QuestionKey.IsCanonical(text));
        }
    }

    [Theory]
    [InlineData("if x:\n    y()\n\nz()", "if x:\n    y()\n\nz()")]
    [InlineData("if x:\n    y()\n\nz()", "\nif x:\r\n    y() \r\n\r\nz()\r\n")]
    public void Lookups_Allocate_Zero_Bytes_Multi_Line(string stored, string asked)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, stored, TestData.ReturnAnswer, TestData.ReturnVector);
        for (int i = 0; i < 100; i++)
        {
            Assert.True(cache.FindExact(scope, asked).IsHit);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        CacheLookupResult hit = cache.FindExact(scope, asked);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.True(hit.IsHit);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void TryStore_Returns_Stored_Then_Replaced_With_Entry_And_EstimatedBytes()
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();

        StoreResult first = cache.TryStore(scope, TestData.ReturnQuestion, TestData.Answer("one"), TestData.ReturnVector);

        Assert.Equal(StoreStatus.Stored, first.Status);
        Assert.True(first.IsStored);
        Assert.NotNull(first.Entry);
        Assert.Equal(first.Entry.EstimatedBytes, first.EstimatedBytes);
        Assert.Equal(
            DefaultSizeEstimator.EstimateEntryBytes(TestData.ReturnQuestion, TestData.ReturnQuestion, "one", TestData.Dimensions, [], hasExpiry: false),
            first.EstimatedBytes);
        Assert.Equal(first.EstimatedBytes, cache.EstimatedBytes);
        Assert.Equal(1, cache.Count);

        StoreResult second = cache.TryStore(scope, $" {TestData.ReturnQuestion} ", TestData.Answer("two!"), TestData.ReturnVector);

        Assert.Equal(StoreStatus.Replaced, second.Status);
        Assert.True(second.IsStored);
        Assert.NotSame(first.Entry, second.Entry);
        Assert.NotEqual(first.Entry.Id, second.Entry.Id);
        Assert.Equal(
            DefaultSizeEstimator.EstimateEntryBytes($" {TestData.ReturnQuestion} ", TestData.ReturnQuestion, "two!", TestData.Dimensions, [], hasExpiry: false),
            second.EstimatedBytes);
        Assert.Equal(second.EstimatedBytes, cache.EstimatedBytes);
        Assert.Equal(1, cache.Count);
        cache.ValidateInvariants();
    }

    [Fact]
    public void FindSimilar_Per_Call_Threshold_Hits_At_Lower_And_Misses_At_Higher()
    {
        InMemoryStore cache = TestData.Cache(threshold: 0.9f);
        CacheScope scope = TestData.Scope();
        CacheEntry stored = cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.Axis);
        float[] query = TestData.AtCosine(0.8f);

        ExactLookupTests.AssertMiss(cache.FindSimilar(scope, query));
        CacheLookupResult lower = cache.FindSimilar(scope, query, 0.7f);
        Assert.Same(stored, lower.Entry);
        Assert.Equal(CacheMatchKind.Semantic, lower.MatchKind);
        Assert.InRange(lower.Similarity, 0.79f, 0.81f);

        InMemoryStore lenient = TestData.Cache(threshold: 0.5f);
        CacheScope lenientScope = TestData.Scope();
        lenient.Store(lenientScope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.Axis);
        Assert.True(lenient.FindSimilar(lenientScope, query).IsHit);
        ExactLookupTests.AssertMiss(lenient.FindSimilar(lenientScope, query, 0.95f));
        Assert.True(lenient.FindSimilar(lenientScope, TestData.Axis, 1f).IsHit);
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(-0.1f)]
    [InlineData(1.0001f)]
    [InlineData(float.NaN)]
    [InlineData(float.PositiveInfinity)]
    [InlineData(float.NegativeInfinity)]
    public void FindSimilar_Per_Call_Threshold_Out_Of_Range_Throws(float threshold)
    {
        InMemoryStore cache = TestData.Cache();
        CacheScope scope = TestData.Scope();
        cache.Store(scope, TestData.ReturnQuestion, TestData.ReturnAnswer, TestData.ReturnVector);

        Assert.Throws<ArgumentOutOfRangeException>(() => cache.FindSimilar(scope, TestData.ReturnVector, threshold));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    [InlineData(99)]
    public void ExactMatch_Option_Rejects_Undefined_Enum_Values(int value)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new InMemoryStoreOptions
        {
            SimilarityThreshold = 0.9f,
            ExactMatch = (ExactMatchMode)value,
        });
    }

    [Fact]
    public void ExactMatch_Option_Defaults_To_Normalized_And_Accepts_Defined_Values()
    {
        Assert.Equal(ExactMatchMode.Normalized, new InMemoryStoreOptions { SimilarityThreshold = 0.9f }.ExactMatch);
        foreach (ExactMatchMode mode in Enum.GetValues<ExactMatchMode>())
        {
            Assert.Equal(mode, new InMemoryStoreOptions { SimilarityThreshold = 0.9f, ExactMatch = mode }.ExactMatch);
        }
    }

    private static string BuildCleanQuestion(int length)
    {
        var builder = new System.Text.StringBuilder();
        int i = 0;
        while (builder.Length < length)
        {
            builder.Append(i++ % 2 == 0 ? "alpha" : "beta").Append(' ');
        }

        return builder.ToString(0, Math.Max(1, length)).Trim() + "?";
    }
}
