using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Proves the kit has teeth: each deliberately broken store must fail the kit tests that cover its bug, and only the kit tests that cover it.</summary>
public sealed class BrokenStoreDetectionTests
{
    private const string Unrelated = nameof(SemdisStoreConformanceTests.ExactLookupFindsStoredEntry);

    [Fact]
    public void RealInMemoryStorePassesEveryKitTest() => Assert.Empty(ConformanceRunner.FailedTests(() => new InMemoryStoreFactory()));

    [Fact]
    public void StoreThatIgnoresScopesFailsIsolationTests()
    {
        IReadOnlyList<string> failed = ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new ScopeIgnoringStore(inner)));

        Assert.Contains(nameof(SemdisStoreConformanceTests.ExactLookupNeverCrossesScopes), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.SemanticLookupNeverCrossesScopes), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.EveryScopeFieldIsolatesEntries), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveScopeOnlyAffectsThatScope), failed);
        Assert.DoesNotContain(Unrelated, failed);
    }

    [Fact]
    public void StoreThatIgnoresExpiryFailsTimeToLiveTests()
    {
        IReadOnlyList<string> failed = ConformanceRunner.FailedTests(BrokenStoreFactory.IgnoringTheClock);

        Assert.Contains(nameof(SemdisStoreConformanceTests.EntryExpiresAtItsDeadline), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.CompactRemovesExpiredEntries), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.PerEntryTimeToLiveReplacesDefault), failed);
        Assert.DoesNotContain(Unrelated, failed);
    }

    [Fact]
    public void StoreThatIgnoresTagsFailsTagTests()
    {
        IReadOnlyList<string> failed = ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new TagIgnoringStore(inner)));

        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveByTagIsScopedToOneScope), failed);
        Assert.DoesNotContain(Unrelated, failed);
    }

    [Fact]
    public void StoreThatIgnoresVersionTokensFailsLateWriteTests()
    {
        IReadOnlyList<string> failed = ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new VersionIgnoringStore(inner)));

        Assert.Contains(nameof(SemdisStoreConformanceTests.LateWriteIsRejectedAfterInvalidation), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveScopeChangesScopeVersion), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveEntryChangesScopeVersion), failed);
        Assert.DoesNotContain(Unrelated, failed);
    }

    [Fact]
    public void StoreThatHonestlyLacksTagsAndTimeToLiveRefusesThemAndPasses()
        => Assert.Empty(ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new RefusingStore(inner), StoreCapabilities.Baseline)));

    [Fact]
    public void RunnerCountsATestThatSkipsItselfAsSkippedNotFailed()
    {
        Func<ISemdisStoreFactory> baselineOnly = () => BrokenStoreFactory.Wrapping(inner => new RefusingStore(inner), StoreCapabilities.Baseline);

        IReadOnlyList<string> skipped = ConformanceRunner.SkippedTests(baselineOnly);

        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries), skipped);
        Assert.Contains(nameof(SemdisStoreConformanceTests.EntryExpiresAtItsDeadline), skipped);
        Assert.DoesNotContain(nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries), ConformanceRunner.FailedTests(baselineOnly));
        Assert.DoesNotContain(Unrelated, skipped);
    }

    [Fact]
    public void StoreThatLacksTagsAndTimeToLiveButSilentlyAcceptsThemFailsRefusalTests()
    {
        IReadOnlyList<string> failed = ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => inner, StoreCapabilities.Baseline));

        Assert.Contains(nameof(SemdisStoreConformanceTests.StoreWithoutTagsRefusesTags), failed);
        Assert.Contains(nameof(SemdisStoreConformanceTests.StoreWithoutTimeToLiveRefusesTimeToLive), failed);
        Assert.DoesNotContain(Unrelated, failed);
    }
}
