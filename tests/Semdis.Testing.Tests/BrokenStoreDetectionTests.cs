using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Proves the kit has teeth: each deliberately broken store must fail exactly the kit tests that cover its bug. The expected lists are sorted ordinally.</summary>
public sealed class BrokenStoreDetectionTests
{
    private const string Unrelated = nameof(SemdisStoreConformanceTests.ExactLookupFindsStoredEntry);

    [Fact]
    public async Task RealInMemoryStorePassesEveryKitTest() => Assert.Empty(await ConformanceRunner.FailedTests(() => new InMemoryStoreFactory()));

    [Fact]
    public async Task StoreThatIgnoresScopesFailsIsolationTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new ScopeIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.EveryScopeFieldIsolatesEntries),
                nameof(SemdisStoreConformanceTests.ExactLookupNeverCrossesScopes),
                nameof(SemdisStoreConformanceTests.RemoveByTagIsScopedToOneScope),
                nameof(SemdisStoreConformanceTests.RemoveScopeOnlyAffectsThatScope),
                nameof(SemdisStoreConformanceTests.ScopedRemoveNeverCrossesScopes),
                nameof(SemdisStoreConformanceTests.SemanticLookupNeverCrossesScopes),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatIgnoresExpiryFailsTimeToLiveTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(BrokenStoreFactory.IgnoringTheClock);

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.CompactRemovesExpiredEntries),
                nameof(SemdisStoreConformanceTests.EntryExpiresAtItsDeadline),
                nameof(SemdisStoreConformanceTests.PerEntryTimeToLiveReplacesDefault),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatIgnoresTagsFailsTagTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new TagIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.DuplicateTagsAreCollapsed),
                nameof(SemdisStoreConformanceTests.InvalidTagsAreRejected),
                nameof(SemdisStoreConformanceTests.RemoveByTagIsScopedToOneScope),
                nameof(SemdisStoreConformanceTests.RemoveByTagRejectsLateWrites),
                nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries),
                nameof(SemdisStoreConformanceTests.RemoveByUnknownTagRemovesNothing),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatIgnoresVersionTokensFailsLateWriteTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new VersionIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.LateWriteIsRejectedAfterInvalidation),
                nameof(SemdisStoreConformanceTests.RemoveByTagRejectsLateWrites),
                nameof(SemdisStoreConformanceTests.RemoveByUnknownTagRemovesNothing),
                nameof(SemdisStoreConformanceTests.RemoveEntryChangesScopeVersion),
                nameof(SemdisStoreConformanceTests.RemoveScopeChangesScopeVersion),
                nameof(SemdisStoreConformanceTests.ScopedRemoveRemovesOwnEntryAndChangesVersion),
                nameof(SemdisStoreConformanceTests.StoreRefusesVersionToken),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatHonestlyLacksTagsAndTimeToLiveRefusesThemAndPasses()
        => Assert.Empty(await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new RefusingStore(inner), StoreCapabilities.Baseline)));

    [Fact]
    public async Task RunnerCountsATestThatSkipsItselfAsSkippedNotFailed()
    {
        Func<ISemdisStoreFactory> baselineOnly = () => BrokenStoreFactory.Wrapping(inner => new RefusingStore(inner), StoreCapabilities.Baseline);

        IReadOnlyList<string> skipped = await ConformanceRunner.SkippedTests(baselineOnly);

        Assert.Contains(nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries), skipped);
        Assert.Contains(nameof(SemdisStoreConformanceTests.EntryExpiresAtItsDeadline), skipped);
        Assert.DoesNotContain(nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries), await ConformanceRunner.FailedTests(baselineOnly));
        Assert.DoesNotContain(Unrelated, skipped);
    }

    [Fact]
    public async Task StoreThatLacksTagsAndTimeToLiveButSilentlyAcceptsThemFailsRefusalTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => inner, StoreCapabilities.Baseline));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.StoreWithoutTagsRefusesTags),
                nameof(SemdisStoreConformanceTests.StoreWithoutTimeToLiveRefusesTimeToLive),
            ],
            failed.Order(StringComparer.Ordinal));
    }
}
