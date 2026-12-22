using System.Text;
using Semdis.Abstractions.Matching;

namespace Semdis.Constants;

/// <summary>Every constant of the Semdis package: limits, defaults, configuration section names and fixed messages.</summary>
internal static class SemdisConstants
{
    /// <summary>Numeric limits.</summary>
    internal static class Limits
    {
        /// <summary>The most scoped-cache handles a cache memoizes. Past it a cheap handle is allocated per call.</summary>
        internal const int MaxMemoizedHandles = 1024;

        /// <summary>The smallest accepted similarity threshold as a range bound, so that 0 itself is rejected.</summary>
        internal const double MinSimilarityThreshold = 0.0000001;

        /// <summary>The largest accepted similarity threshold as a range bound.</summary>
        internal const double MaxSimilarityThresholdRange = 1.0;

        /// <summary>The largest accepted similarity threshold as a float.</summary>
        internal const float MaxSimilarityThreshold = 1f;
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

        /// <summary>The single-entry bytes limit.</summary>
        internal const string MaxEntryBytes = "Limits.MaxEntryBytes";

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

    /// <summary>Fixed message texts.</summary>
    internal static class Messages
    {
        /// <summary>Thrown when component options are requested outside cache composition.</summary>
        internal const string ComponentOptionsOutsideComposition = "Component options are only available while the cache is being composed.";

        /// <summary>Thrown when two AddSemdis calls bind different configuration sections.</summary>
        internal const string ConfigurationConflict = "AddSemdis was called more than once with different configuration sections. Pass the configuration to one call only.";

        /// <summary>Composite format for the missing-threshold message: cache name.</summary>
        internal static readonly CompositeFormat SimilarityThresholdRequired = CompositeFormat.Parse("Cache '{0}': SimilarityThreshold is required.");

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

        /// <summary>Composite format for a UseStore selector that returned no store factory: cache name.</summary>
        internal static readonly CompositeFormat StoreFactorySelectorReturnedNull = CompositeFormat.Parse("Cache '{0}': the UseStore selector returned null. Return a store factory, or remove the UseStore call to use the default store.");

        /// <summary>Reported when the startup check cannot find the cache provider.</summary>
        internal const string ProviderNotRegistered = "ISemdisCacheProvider is not registered.";
    }
}
