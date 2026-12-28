using System.Collections.Frozen;
using System.Text;
using Semdis.Abstractions.Matching;

namespace Semdis.Constants;

/// <summary>Every constant of the Semdis package: limits, defaults, configuration section names and fixed messages.</summary>
internal static class SemdisConstants
{
    /// <summary>Compiler diagnostics.</summary>
    internal static class Diagnostics
    {
        /// <summary>Marks an extension point that may still change. The same id as in Semdis.Abstractions.</summary>
        internal const string ExperimentalId = "SEMDIS001";
    }

    /// <summary>Assemblies that an application can leave out.</summary>
    internal static class Assemblies
    {
        /// <summary>The simple name of the in-memory engine's assembly.</summary>
        internal const string InMemory = "Semdis.InMemory";
    }

    /// <summary>Numeric limits.</summary>
    internal static class Limits
    {
        /// <summary>The most scoped-cache handles a cache memoizes. Past it a cheap handle is allocated per call.</summary>
        internal const int MaxMemoizedHandles = 1024;

        /// <summary>The most questions that one call to the embedder gets when many answers are loaded. Small enough for the usual limits of providers.</summary>
        internal const int SeedBatchSize = 64;

        /// <summary>Decimals kept of a tenant's share of the entries, as the in-memory store does, so the error of a double does not make one entry less than one.</summary>
        internal const int TenantShareDecimals = 6;

        /// <summary>The smallest accepted similarity threshold as a range bound, so that 0 itself is rejected.</summary>
        internal const double MinSimilarityThreshold = 0.0000001;

        /// <summary>The largest accepted similarity threshold as a range bound.</summary>
        internal const double MaxSimilarityThresholdRange = 1.0;

        /// <summary>The largest accepted similarity threshold as a float.</summary>
        internal const float MaxSimilarityThreshold = 1f;

        /// <summary>The shortest time between two sweeps, as the text a range attribute takes.</summary>
        internal const string MinSweepInterval = "00:00:01";

        /// <summary>The longest time between two sweeps, in whole days. A timer takes a little over 49.</summary>
        internal const string MaxSweepInterval = "49.00:00:00";

        /// <summary>The shortest time a circuit breaker stays open, as the text a range attribute takes.</summary>
        internal const string MinBreakDuration = "00:00:01";

        /// <summary>The longest time a circuit breaker stays open without trying again.</summary>
        internal const string MaxBreakDuration = "1.00:00:00";

        /// <summary>The shortest time after which a cancelled call can count as a failure: every cancelled call counts.</summary>
        internal const string MinCancelledCallDurationFrom = "00:00:00";

        /// <summary>The longest time after which a cancelled call can count as a failure.</summary>
        internal const string MinCancelledCallDurationTo = "1.00:00:00";
    }

    /// <summary>Default values.</summary>
    internal static class Defaults
    {
        /// <summary>The name of the cache that unkeyed resolution falls back to.</summary>
        internal const string CacheName = "default";

        /// <summary>The cache name shown in validation messages when none is given.</summary>
        internal const string UnnamedCacheDisplayName = "(default)";

        /// <summary>How exact lookups compare question text. Mirrors the InMemory default, which this package cannot see.</summary>
        internal const ExactMatchMode ExactMatch = ExactMatchMode.Normalized;

        /// <summary>The time between two sweeps of a cache.</summary>
        internal static readonly TimeSpan SweepInterval = TimeSpan.FromMinutes(5);

        /// <summary>The failures in a row that open a circuit breaker.</summary>
        internal const int FailureThreshold = 5;

        /// <summary>The time a circuit breaker stays open before it tries again.</summary>
        internal static readonly TimeSpan BreakDuration = TimeSpan.FromSeconds(30);

        /// <summary>The time a call must have run for its cancellation to count as a failure.</summary>
        internal static readonly TimeSpan MinCancelledCallDuration = TimeSpan.FromSeconds(1);

        /// <summary>What is saved of the sources of an answer.</summary>
        internal const SemdisSourceContent SaveSources = SemdisSourceContent.None;

        /// <summary>The most sources of one answer.</summary>
        internal const int MaxSources = 20;

        /// <summary>The longest passage of a source, in characters.</summary>
        internal const int MaxPassageChars = 2000;

        /// <summary>The most bytes the sources of one answer take together: 64 KB.</summary>
        internal const int MaxSourceBytes = 65536;

        /// <summary>Whether entries can be removed by the id of a source.</summary>
        internal const bool AllowRemovalBySource = true;

        /// <summary>How sure a calibrated threshold must be.</summary>
        internal const double CalibrationConfidence = 0.95;
    }

    /// <summary>Steps of the threshold calibrator.</summary>
    internal static class Calibration
    {
        /// <summary>The calibrator tries every threshold that is a multiple of 1 divided by this.</summary>
        internal const int StepsPerUnit = 100;

        /// <summary>How often the search for the upper bound of the wrong rate halves its range. 60 times is as exact as a double.</summary>
        internal const int BoundSteps = 60;
    }

    /// <summary>Configuration section names.</summary>
    internal static class Configuration
    {
        /// <summary>The section holding options applied to every cache.</summary>
        internal const string DefaultsSection = "Defaults";

        /// <summary>The section holding the per-cache options.</summary>
        internal const string CachesSection = "Caches";

        /// <summary>The section, under a cache, holding component options.</summary>
        internal const string ComponentsSection = "Components";

        /// <summary>The component section of the HNSW vector index.</summary>
        internal const string HnswIndexSection = "HnswIndex";

        /// <summary>The component section of the two-step vector index.</summary>
        internal const string TwoStepIndexSection = "TwoStepIndex";
    }

    /// <summary>Names of the settings the capability check reports.</summary>
    internal static class Settings
    {
        /// <summary>The default time to live.</summary>
        internal const string TimeToLive = "TimeToLive";

        /// <summary>The entry-count limit.</summary>
        internal const string MaxEntries = "Limits.MaxEntries";

        /// <summary>The total-bytes limit.</summary>
        internal const string MaxBytes = "Limits.MaxBytes";

        /// <summary>The share of the limits one tenant may hold.</summary>
        internal const string MaxTenantShare = "Limits.MaxTenantShare";

        /// <summary>What is saved of sources.</summary>
        internal const string SaveSources = "Sources.Save";

        /// <summary>Removal by the id of a source.</summary>
        internal const string AllowRemovalBySource = "Sources.AllowRemovalBySource";

        /// <summary>The question normalizer override.</summary>
        internal const string UseNormalizer = "UseNormalizer";

        /// <summary>The vector index override.</summary>
        internal const string UseVectorIndex = "UseVectorIndex";

        /// <summary>The eviction policy override.</summary>
        internal const string UseEvictionPolicy = "UseEvictionPolicy";

        /// <summary>The size estimator override.</summary>
        internal const string UseSizeEstimator = "UseSizeEstimator";

        /// <summary>The match guard override.</summary>
        internal const string UseMatchGuard = "UseMatchGuard";
    }

    /// <summary>Codes that say why the sources of an answer kept it out of the cache.</summary>
    internal static class Rejections
    {
        /// <summary>Too many sources.</summary>
        internal const string SourceCount = "source_count";

        /// <summary>A passage is too long.</summary>
        internal const string PassageLength = "passage_length";

        /// <summary>The sources take too many bytes together.</summary>
        internal const string SourceBytes = "source_bytes";

        /// <summary>The whole entry takes too many bytes.</summary>
        internal const string EntryBytes = "entry_bytes";

        /// <summary>The source policy refused and gave no code.</summary>
        internal const string Policy = "source_policy";

        /// <summary>The source policy threw.</summary>
        internal const string PolicyError = "source_policy_error";

        /// <summary>The codes of the size limits. Metrics report no other, because a store of someone else could give any text.</summary>
        internal static readonly FrozenSet<string> SizeCodes = FrozenSet.ToFrozenSet([SourceCount, PassageLength, SourceBytes, EntryBytes], StringComparer.Ordinal);
    }

    /// <summary>Metric names, units, tags and values. The meter name and the shared tag keys match the chat middleware's.</summary>
    internal static class Telemetry
    {
        /// <summary>The meter name.</summary>
        internal const string MeterName = "Semdis";

        /// <summary>The bucket boundaries of every duration histogram, in seconds: 1 microsecond to 1 second.</summary>
        internal static readonly double[] DurationBuckets =
        [
            0.000001,
            0.000005,
            0.00001,
            0.000025,
            0.00005,
            0.0001,
            0.00025,
            0.0005,
            0.001,
            0.0025,
            0.005,
            0.01,
            0.025,
            0.05,
            0.1,
            0.25,
            1,
        ];

        /// <summary>Instrument names.</summary>
        internal static class Metrics
        {
            internal const string Lookups = "semdis.cache.lookups";
            internal const string LookupDuration = "semdis.cache.lookup.duration";
            internal const string Writes = "semdis.cache.writes";
            internal const string WriteDuration = "semdis.cache.write.duration";
            internal const string Removals = "semdis.cache.removals";
            internal const string Errors = "semdis.cache.errors";
            internal const string Fallbacks = "semdis.cache.fallbacks";
            internal const string Entries = "semdis.cache.entries";
            internal const string Size = "semdis.cache.size";
            internal const string EntriesLimit = "semdis.cache.entries.limit";
            internal const string SizeLimit = "semdis.cache.size.limit";
        }

        /// <summary>Instrument units.</summary>
        internal static class Units
        {
            internal const string Lookup = "{lookup}";
            internal const string Write = "{write}";
            internal const string Entry = "{entry}";
            internal const string Error = "{error}";
            internal const string Failure = "{failure}";
            internal const string Seconds = "s";
            internal const string Bytes = "By";
        }

        /// <summary>Instrument descriptions.</summary>
        internal static class Descriptions
        {
            internal const string Lookups = "Store lookups by stage and result. A hit means found, not served.";
            internal const string LookupDuration = "Store lookup duration.";
            internal const string Writes = "Store writes by result.";
            internal const string WriteDuration = "Store write duration.";
            internal const string Removals = "Entries removed on request or by compaction. Evictions are not counted.";
            internal const string Errors = "Store calls that threw, by operation. Cancelled calls are not errors.";
            internal const string Fallbacks = "Cache failures that GetOrCreateAsync went on without, by operation.";
            internal const string Entries = "Entries held, for stores that track their size.";
            internal const string Size = "Estimated bytes held, for stores that track their size.";
            internal const string EntriesLimit = "The configured entry limit.";
            internal const string SizeLimit = "The configured byte limit.";
        }

        /// <summary>Tag keys.</summary>
        internal static class Tags
        {
            internal const string CacheName = "semdis.cache.name";
            internal const string Stage = "semdis.stage";
            internal const string Result = "semdis.result";
            internal const string Reason = "semdis.reason";
            internal const string Operation = "semdis.operation";
            internal const string ErrorType = "error.type";
        }

        /// <summary>The bounded tag values.</summary>
        internal static class Values
        {
            internal const string Exact = "exact";
            internal const string Semantic = "semantic";
            internal const string Hit = "hit";
            internal const string Miss = "miss";
            internal const string Cancelled = "cancelled";
            internal const string Error = "error";
            internal const string Stored = "stored";
            internal const string Replaced = "replaced";
            internal const string RejectedTooLarge = "rejected_too_large";
            internal const string RejectedStaleScope = "rejected_stale_scope";
            internal const string RejectedByPolicy = "rejected_by_policy";
            internal const string ReasonEntry = "entry";
            internal const string ReasonTag = "tag";
            internal const string ReasonScope = "scope";
            internal const string ReasonTenant = "tenant";
            internal const string ReasonExpired = "expired";
            internal const string OperationVersion = "version";
            internal const string OperationEmbedding = "embedding";
            internal const string OperationWrite = "write";
            internal const string OperationRemove = "remove";
            internal const string OperationCompact = "compact";
        }
    }

    /// <summary>Fixed message texts.</summary>
    internal static class Messages
    {
        /// <summary>Thrown when component options are requested outside cache composition.</summary>
        internal const string ComponentOptionsOutsideComposition = "Component options are only available while the cache is being composed.";

        /// <summary>Thrown when two AddSemdis calls bind different configuration sections.</summary>
        internal const string ConfigurationConflict = "AddSemdis was called more than once with different configuration sections. Pass the configuration to one call only.";

        /// <summary>Composite format for the missing-threshold message: cache name.</summary>
        internal static readonly CompositeFormat SimilarityThresholdRequired = CompositeFormat.Parse("Cache '{0}': SimilarityThreshold is required.");

        /// <summary>Composite format for a generator that reports no vector size: cache name, model id.</summary>
        internal static readonly CompositeFormat EmbeddingDimensionsUnknown = CompositeFormat.Parse("Cache '{0}': the embedding dimensions are unknown. The generator does not report the vector size of model '{1}', and Semdis never guesses it. Set Embedding:Dimensions to the model's vector size, in configuration or with Configure(o => o.Embedding.Dimensions = <size>). Without dependency injection: SemdisCache.Create(name, b => b.Configure(o => {{ o.SimilarityThreshold = <threshold>; o.Embedding.Dimensions = <size>; }}).UseEmbeddingGenerator(generator)). Or, if the adapter and the model take a size, pass it to the adapter, for example AsIEmbeddingGenerator(1536).");

        /// <summary>Composite format for a store that lacks the baseline: cache name, store name, missing capabilities.</summary>
        internal static readonly CompositeFormat MissingBaseline = CompositeFormat.Parse("Cache '{0}': store '{1}' does not support StoreCapabilities.{2}, which every store must support. A store must report StoreCapabilities.Baseline (SemanticSearch, ExactMatch and ScopeVersions).");

        /// <summary>Composite format for a setting the store cannot honour: cache name, setting, how it is set, store name, missing capability.</summary>
        internal static readonly CompositeFormat SettingNeedsCapability = CompositeFormat.Parse("Cache '{0}': {1} {2} but store '{3}' does not support StoreCapabilities.{4}. Remove the setting or use a store that supports it.");

        /// <summary>Composite format for a value setting: the value.</summary>
        internal static readonly CompositeFormat IsSetTo = CompositeFormat.Parse("is set to {0}");

        /// <summary>Text for an override that was registered.</summary>
        internal const string IsConfigured = "is configured";

        /// <summary>Composite format for a store type that cannot be created: cache name, factory type name.</summary>
        internal static readonly CompositeFormat StoreFactoryNotCreatable = CompositeFormat.Parse("Cache '{0}': store factory '{1}' is not registered in the container and has no public parameterless constructor. Register it with AddSingleton, or give it a parameterless constructor.");

        /// <summary>Composite format for a cache that needs the in-memory store in an application without that assembly: cache name.</summary>
        internal static readonly CompositeFormat InMemoryAssemblyMissing = CompositeFormat.Parse("Cache '{0}' uses the in-memory store, but the assembly Semdis.InMemory is not part of this application. Choose another store with UseStore, or remove the package reference that excludes Semdis.InMemory (ExcludeAssets) from the project file.");

        /// <summary>Composite format for a UseStore selector that returned no store factory: cache name.</summary>
        internal static readonly CompositeFormat StoreFactorySelectorReturnedNull = CompositeFormat.Parse("Cache '{0}': the UseStore selector returned null. Return a store factory, or remove the UseStore call to use the default store.");

        /// <summary>Composite format for a store decorator that returned no store: cache name, decorator type name.</summary>
        internal static readonly CompositeFormat StoreDecoratorReturnedNull = CompositeFormat.Parse("Cache '{0}': store decorator '{1}' returned null. Return the store it was given to leave it unchanged.");

        /// <summary>Composite format for an embedder decorator that returned no embedder: cache name, decorator type name.</summary>
        internal static readonly CompositeFormat EmbedderDecoratorReturnedNull = CompositeFormat.Parse("Cache '{0}': embedder decorator '{1}' returned null. Return the embedder it was given to leave it unchanged.");

        /// <summary>Composite format for a store call refused by the circuit breaker: cache name.</summary>
        internal static readonly CompositeFormat StoreCircuitOpen = CompositeFormat.Parse("Cache '{0}': the store failed several times in a row, so it is not called for now.");

        /// <summary>Composite format for an embedder call refused by the circuit breaker: cache name.</summary>
        internal static readonly CompositeFormat EmbedderCircuitOpen = CompositeFormat.Parse("Cache '{0}': the embedder failed several times in a row, so it is not called for now.");

        /// <summary>Thrown when a circuit breaker built by hand gets settings it cannot work with.</summary>
        internal const string CircuitBreakerOptionsOutOfRange = "FailureThreshold and BreakDuration must be greater than zero, and MinCancelledCallDuration must not be negative.";

        /// <summary>Thrown when a sweeper is given a second cache.</summary>
        internal const string SweeperAlreadyStarted = "This sweeper was already started. Each cache needs its own.";

        /// <summary>Composite format for a list of sources given to a cache that saves none of them: cache name.</summary>
        internal static readonly CompositeFormat SourcesNotSaved = CompositeFormat.Parse("Cache '{0}': a response without an answer has only sources, and this cache saves none. Set Sources:Save.");

        /// <summary>Thrown when a seed of a bulk load cannot be an entry.</summary>
        internal const string SeedIncomplete = "Every seed needs an answer and at least one question, and no question may be empty or only white space.";

        /// <summary>Composite format for an embedder that did not return one vector for each text: cache name, vectors, texts.</summary>
        internal static readonly CompositeFormat EmbeddingCountMismatch = CompositeFormat.Parse("Cache '{0}': the embedder returned {1} vectors for {2} texts, so it is unknown which vector belongs to which text.");

        /// <summary>Composite format for a removal by source that cannot find anything: cache name.</summary>
        internal static readonly CompositeFormat RemovalBySourceOff = CompositeFormat.Parse("Cache '{0}': entries cannot be removed by source. Set Sources:Save, and leave Sources:AllowRemovalBySource on.");

        /// <summary>Composite format for a UseSourcePolicy factory that returned no policy: cache name.</summary>
        internal static readonly CompositeFormat SourcePolicyNull = CompositeFormat.Parse("Cache '{0}': the UseSourcePolicy factory returned null.");

        /// <summary>Composite format for an answer kept out of the cache: the code of the reason.</summary>
        internal static readonly CompositeFormat EntryRefused = CompositeFormat.Parse("The answer was not cached: {0}.");

        /// <summary>Thrown when a calibration gets a threshold that a cache cannot have.</summary>
        internal const string ObservedThresholdOutOfRange = "The observed threshold must be greater than 0 and at most 1.";

        /// <summary>Thrown when a wrong rate or confidence is out of range.</summary>
        internal const string ShareOutOfRange = "The value must be greater than 0 and less than 1. For example, write 2% as 0.02.";

        /// <summary>Thrown when a match given to a calibration could not have been a hit.</summary>
        internal const string MatchBelowObservedThreshold = "Every match needs a similarity at or above the observed threshold. Pass the threshold that the cache had while the matches were collected, and leave out misses.";

        /// <summary>Reported when the startup check cannot find the cache provider.</summary>
        internal const string ProviderNotRegistered = "ISemdisCacheProvider is not registered.";
    }
}
