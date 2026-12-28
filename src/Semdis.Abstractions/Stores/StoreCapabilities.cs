using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Stores;

/// <summary>What a store can do. A store factory reports these so Semdis can fail at startup, with a plain message, instead of silently ignoring a setting.</summary>
[Flags]
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public enum StoreCapabilities
{
    /// <summary>The store supports nothing.</summary>
    None = 0,

    /// <summary>The store finds entries by embedding similarity.</summary>
    SemanticSearch = 1,

    /// <summary>The store finds entries by question text.</summary>
    ExactMatch = 2,

    /// <summary>The store keeps per-entry tags and can remove entries by tag.</summary>
    Tags = 4,

    /// <summary>The store expires entries after a time to live.</summary>
    TimeToLive = 8,

    /// <summary>The store keeps scope version tokens and rejects late writes.</summary>
    ScopeVersions = 16,

    /// <summary>The store enforces the entry-count and byte limits.</summary>
    SizeLimits = 32,

    /// <summary>The store accepts in-memory component overrides such as a custom vector index or eviction policy.</summary>
    ComponentOverrides = 64,

    /// <summary>The store keeps the sources of an answer (<see cref="Results.CachedResponse.Sources"/>).</summary>
    Sources = 128,

    /// <summary>The store can remove every entry of a tenant (<see cref="Interfaces.ISemdisStore.RemoveTenantAsync"/>).</summary>
    TenantRemoval = 256,

    /// <summary>What the cache facade always needs: exact lookup, semantic lookup and scope versions. Every store must report it.</summary>
    Baseline = SemanticSearch | ExactMatch | ScopeVersions,
}
