using Semdis.Abstractions.Caching;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Scoping;
using Semdis.Abstractions.Stores;
using Semdis.Stores;
using Semdis.Testing.Conformance;
using Semdis.Testing.SampleProvider;

namespace Semdis.Testing.Tests;

/// <summary>Proves the kit has teeth: each deliberately broken store must fail exactly the kit tests that cover its bug. The expected lists are sorted ordinally.</summary>
public sealed class BrokenStoreDetectionTests
{
    private const string Unrelated = nameof(SemdisStoreConformanceTests.ExactLookupFindsStoredEntry);

    [Fact]
    public async Task RealInMemoryStorePassesEveryKitTest() => Assert.Empty(await ConformanceRunner.FailedTests(() => new InMemoryStoreFactory()));

    // A database store keeps one table per cache name, so a second store of the same name sees the first one's rows,
    // whatever its settings. Each store of a kit test must therefore be its own cache, named [a-z0-9_]+.
    [Fact]
    public async Task StoreSharedByCacheNamePassesEveryKitTest_AndEachStoreOfATestHasItsOwnPlainName()
    {
        var names = new List<string>();
        var stores = new Dictionary<string, ISemdisStore>(StringComparer.Ordinal);
        BrokenStoreFactory Factory() => new(context =>
        {
            names.Add(context.CacheName);
            if (!stores.TryGetValue(context.CacheName, out ISemdisStore? store))
            {
                store = new InMemoryStoreFactory().Create(context);
                stores.Add(context.CacheName, store);
            }

            return store;
        });

        Assert.Empty(await ConformanceRunner.FailedTests(() => { stores.Clear(); return Factory(); }, sharesData: true));
        Assert.All(names, name => Assert.Matches("^[a-z0-9_]+$", name));
        Assert.Contains(names, name => name != names[0]);
    }

    [Fact]
    public async Task StoreThatIgnoresScopesFailsIsolationTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new ScopeIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.CandidatesObeyTheRulesOfASemanticLookup),
                nameof(SemdisStoreConformanceTests.EveryScopeFieldIsolatesEntries),
                nameof(SemdisStoreConformanceTests.ExactLookupNeverCrossesScopes),
                nameof(SemdisStoreConformanceTests.HitReturnsEntryAsStored),
                nameof(SemdisStoreConformanceTests.LateWriteIsRejectedAfterTenantRemoval),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveConcurrentTenantRemoval),
                nameof(SemdisStoreConformanceTests.OtherScopesDoNotCrowdOutAMatch),
                nameof(SemdisStoreConformanceTests.RemoveByTagIsScopedToOneScope),
                nameof(SemdisStoreConformanceTests.RemoveScopeOnlyAffectsThatScope),
                nameof(SemdisStoreConformanceTests.RemoveTenantRemovesEveryScopeOfThatTenantOnly),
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
                nameof(SemdisStoreConformanceTests.ExpiredCloserEntryDoesNotHideLiveEntry),
                nameof(SemdisStoreConformanceTests.HitReturnsEntryAsStored),
                nameof(SemdisStoreConformanceTests.PerEntryTimeToLiveReplacesDefault),
                nameof(SemdisStoreConformanceTests.ReplacingAnEntryReplacesItsTimeToLive),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatIgnoresTagsFailsTagTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new TagIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.CancelledTokenStopsEveryCallAndChangesNothing),
                nameof(SemdisStoreConformanceTests.ConcurrentRemovalsByTagEachRaiseTheScopeVersion),
                nameof(SemdisStoreConformanceTests.DuplicateTagsAreCollapsed),
                nameof(SemdisStoreConformanceTests.HitReturnsEntryAsStored),
                nameof(SemdisStoreConformanceTests.InvalidTagsAreRejected),
                nameof(SemdisStoreConformanceTests.LargeScopeRemovalsCoverEveryEntry),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveRemovalByTagOrId),
                nameof(SemdisStoreConformanceTests.RemoveByTagIsScopedToOneScope),
                nameof(SemdisStoreConformanceTests.RemoveByTagRejectsLateWrites),
                nameof(SemdisStoreConformanceTests.RemoveByTagRemovesTaggedEntries),
                nameof(SemdisStoreConformanceTests.RemoveByUnknownTagRemovesNothing),
                nameof(SemdisStoreConformanceTests.ReplacingAnEntryReplacesItsTags),
                nameof(SemdisStoreConformanceTests.TagsOfSourcesDoNotUseUpTheTagsOfTheCaller),
                nameof(SemdisStoreConformanceTests.UnusualTextIsKeptExactlyOrRefused),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatDropsSourcesFailsTheSourceTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new SourceDroppingStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.HitReturnsTheSourcesAsStored),
                nameof(SemdisStoreConformanceTests.ListOfSourcesWithoutAnAnswerIsFound),
                nameof(SemdisStoreConformanceTests.ReplacingAnEntryReplacesItsSources),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatKeepsTheSourcesOfAReplacedAnswerFailsTheReplacementTest()
        => Assert.Equal(
            [nameof(SemdisStoreConformanceTests.ReplacingAnEntryReplacesItsSources)],
            await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new SourceKeepingStore(inner))));

    [Fact]
    public async Task StoreThatIgnoresVersionTokensFailsLateWriteTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new VersionIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.CancelledTokenStopsEveryCallAndChangesNothing),
                nameof(SemdisStoreConformanceTests.ConcurrentRemovalsByTagEachRaiseTheScopeVersion),
                nameof(SemdisStoreConformanceTests.LateWriteIsRejectedAfterInvalidation),
                nameof(SemdisStoreConformanceTests.LateWriteIsRejectedAfterTenantRemoval),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveConcurrentInvalidation),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveConcurrentTenantRemoval),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveRemovalByTagOrId),
                nameof(SemdisStoreConformanceTests.RejectedReplaceKeepsTheOldEntry),
                nameof(SemdisStoreConformanceTests.RemoveByTagRejectsLateWrites),
                nameof(SemdisStoreConformanceTests.RemoveByUnknownTagRemovesNothing),
                nameof(SemdisStoreConformanceTests.RemoveEntryChangesScopeVersion),
                nameof(SemdisStoreConformanceTests.RemoveScopeChangesScopeVersion),
                nameof(SemdisStoreConformanceTests.ScopedRemoveRemovesOwnEntryAndChangesVersion),
                nameof(SemdisStoreConformanceTests.StoreRefusesVersionToken),
                nameof(SemdisStoreConformanceTests.TryStoreResultCarriesItsStatusAndEntry),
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
    public async Task StoreThatLacksCapabilitiesButSilentlyAcceptsThemFailsRefusalTests()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => inner, StoreCapabilities.Baseline));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.StoreWithoutTagsRefusesTags),
                nameof(SemdisStoreConformanceTests.StoreWithoutTenantRemovalRefusesIt),
                nameof(SemdisStoreConformanceTests.StoreWithoutTimeToLiveRefusesTimeToLive),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task SampleProviderPassesEveryKitTestAndSkipsOnlyWhatItLacks()
    {
        Assert.Empty(await ConformanceRunner.FailedTests(() => new SampleStoreFactory(), sharesData: true, severalCandidates: true));
        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.EntryLimitEvictsOlderEntries),
                nameof(SemdisStoreConformanceTests.OversizedEntryIsRejected),
                nameof(SemdisStoreConformanceTests.StoreWithoutTagsRefusesTags),
                nameof(SemdisStoreConformanceTests.StoreWithoutTenantRemovalRefusesIt),
                nameof(SemdisStoreConformanceTests.StoreWithoutTimeToLiveRefusesTimeToLive),
            ],
            (await ConformanceRunner.SkippedTests(() => new SampleStoreFactory(), sharesData: true, severalCandidates: true)).Order(StringComparer.Ordinal));
    }

    // The same, for the rules of a provider built on SemdisStoreBase and for keeping caches apart.
    [Theory]
    [InlineData(Flaw.UnguardedRecordWrite, nameof(SemdisStoreConformanceTests.RecordWritesNeverReplaceANewerVersion))]
    [InlineData(Flaw.CheckThenWriteState, nameof(SemdisStoreConformanceTests.ConcurrentRemovalsByTagEachRaiseTheScopeVersion), nameof(SemdisStoreConformanceTests.ConcurrentRemovalsOfOneEntryReportItOnce))]
    [InlineData(Flaw.DeleteIgnoresEntryId, nameof(SemdisStoreConformanceTests.DeletesNeedTheSameEntryId))]
    [InlineData(Flaw.DeleteKeepsOtherScopes, nameof(SemdisStoreConformanceTests.DeletesNeedTheSameEntryId), nameof(SemdisStoreConformanceTests.RemoveTenantRemovesEveryScopeOfThatTenantOnly))]
    [InlineData(Flaw.SearchReturnsOne, nameof(SemdisStoreConformanceTests.SearchReturnsTheNearestQualifyingRecords))]
    [InlineData(Flaw.SharedByEveryCache, nameof(SemdisStoreConformanceTests.CachesDoNotShareEntries))]
    public async Task StoreBaseProviderThatBreaksARuleFailsItsTests(Flaw flaw, params string[] expected)
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() =>
        {
            var database = new SampleDatabase();
            return new BrokenStoreFactory(context => new FlawedStore(database, context, flaw), new SampleStoreFactory().Capabilities);
        });

        Assert.Equal(expected, failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatIgnoresCancellationFailsCancellationTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new CancellationIgnoringStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.CancelledTokenStopsEveryCallAndChangesNothing),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatChecksCancellationAfterTheWorkFailsCancellationTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new CancellationIgnoringStore(inner, throwAfterWork: true)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.CancelledTokenStopsEveryCallAndChangesNothing),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatReportsEveryWriteAsReplacedFailsResultTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new StatusMislabellingStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.TryStoreResultCarriesItsStatusAndEntry),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatCountsRemovedEntriesFailsStatsTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new TombstoneCountingStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.StatsMoveWithStoresAndRemovals),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatFoldsCompatibilityCharactersFailsUnicodeTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new CompatibilityFoldingStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ExactMatchingAgreesWithSharedNormalizer),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatJoinsLinesFailsExactMatchingTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new LineJoiningStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ExactMatchingAgreesWithSharedNormalizer),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatReturnsTheKeyAsTheQuestionFailsRoundTripTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new QuestionLosingStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.HitReturnsEntryAsStored),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatChecksTheVersionThenWritesFailsLateWriteStressTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new CheckThenWriteStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveConcurrentInvalidation),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveConcurrentTenantRemoval),
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveRemovalByTagOrId),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatDoesNotNormalizeVectorsFailsCosineTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new UnnormalizedVectorStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.VectorsThatAreNotUnitLengthAreScoredByCosine),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatKeepsOldTagsOnReplaceFailsReplaceTagsTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new StaleOptionsStore(inner, keepTags: true)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ReplacingAnEntryReplacesItsTags),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatKeepsOldTimeToLiveOnReplaceFailsReplaceTimeToLiveTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new StaleOptionsStore(inner, keepTimeToLive: true)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ReplacingAnEntryReplacesItsTimeToLive),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatChecksExpiryAfterTheTopEntryFailsHiddenEntryTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => new BrokenStoreFactory(context => new ExpiryAfterTopOneStore(new InMemoryStoreFactory().Create(context), context.TimeProvider)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ExpiredCloserEntryDoesNotHideLiveEntry),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatRemovesOnlyTheFirstPageFailsLargeRemovalTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new FirstPageStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.LargeScopeRemovalsCoverEveryEntry),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatFiltersByScopeAfterTheSearchFailsCrowdingTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new CrowdedSearchStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.OtherScopesDoNotCrowdOutAMatch),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatCutsLongKeysFailsLongQuestionTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new TruncatingKeyStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.LongQuestionsThatDifferAtTheEndStayApart),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatSilentlyChangesUnusualTextFailsTextTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new ByteTextStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.UnusualTextIsKeptExactlyOrRefused),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatOverflowsOnAHugeTimeToLiveFailsTimeToLiveTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => new BrokenStoreFactory(context => new OverflowingExpiryStore(new InMemoryStoreFactory().Create(context), context.TimeProvider)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.HugeTimeToLiveIsAccepted),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatInsertsConcurrentWritesTwiceFailsOneEntryTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new DuplicatingStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ConcurrentWritesOfOneQuestionLeaveOneEntry),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatDeletesTheOldEntryOfARejectedWriteFailsRejectedReplaceTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new DestroyingReplaceStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.RejectedReplaceKeepsTheOldEntry),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task StoreThatReportsOneRemovalTwiceFailsRemovalTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new SharedRemovalStore(inner)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.ConcurrentRemovalsOfOneEntryReportItOnce),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    // Every store of the in-memory factory has data of its own, so claiming that two share it is wrong.
    [Fact]
    public async Task StoreThatDoesNotShareDataFailsSecondInstanceTest()
    {
        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => new InMemoryStoreFactory(), sharesData: true);

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.SecondStoreInstanceSeesTheSameData),
            ],
            failed.Order(StringComparer.Ordinal));
    }

    // The older stress test removes whole scopes and writes new, untagged entries; each case is broken only on a path it never takes.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StoreThatGuardsOnlySomeWritesFailsLateWriteRemovalTest(bool taggedWrites)
    {
        Func<ISemdisStore, CacheScope, string, CacheEntryOptions, ValueTask<bool>> unguarded = taggedWrites
            ? (_, _, _, options) => ValueTask.FromResult(options.Tags is not null)
            : async (inner, scope, question, _) => (await inner.FindExactAsync(scope, question)).IsHit;

        IReadOnlyList<string> failed = await ConformanceRunner.FailedTests(() => BrokenStoreFactory.Wrapping(inner => new CheckThenWriteStore(inner, unguarded)));

        Assert.Equal(
            [
                nameof(SemdisStoreConformanceTests.LateWritesNeverSurviveRemovalByTagOrId),
            ],
            failed.Order(StringComparer.Ordinal));
    }
}
