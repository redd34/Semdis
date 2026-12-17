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
    }

    /// <summary>Fixed message texts.</summary>
    internal static class Messages
    {
        /// <summary>Thrown when component options are requested outside cache composition.</summary>
        internal const string ComponentOptionsOutsideComposition = "Component options are only available while the cache is being composed.";

        /// <summary>Thrown when two AddSemdis calls bind different configuration sections.</summary>
        internal const string ConfigurationConflict = "AddSemdis was called more than once with different configuration sections. Pass the configuration to one call only.";

        /// <summary>Reported when the startup check cannot find the cache provider.</summary>
        internal const string ProviderNotRegistered = "ISemdisCacheProvider is not registered.";
    }
}
