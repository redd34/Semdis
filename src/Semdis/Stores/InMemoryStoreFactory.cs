using System.Globalization;
using System.Runtime.CompilerServices;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Constants;
using Semdis.InMemory;
using Semdis.InMemory.Sizing;

namespace Semdis.Stores;

/// <summary>
/// Builds the <see cref="InMemoryStore"/> of a cache. This is the default store. When the context comes from the composer
/// (<see cref="ComposedStoreCreationContext"/>) the in-memory component overrides (<c>UseNormalizer</c>, <c>UseVectorIndex</c> and so on) apply;
/// for any other context the engine defaults are used.
/// </summary>
/// <remarks>
/// An application can leave the <c>Semdis.InMemory</c> assembly out. Then this factory can still be registered, and only creating a store
/// throws <see cref="InvalidOperationException"/>.
/// </remarks>
/// <param name="normalizerFactory">Builds the default question normalizer for the exact-match mode, or <see langword="null"/> for the engine default.</param>
public class InMemoryStoreFactory(IQuestionNormalizerFactory? normalizerFactory = null) : SemdisStoreFactoryBase
{
    /// <inheritdoc/>
    public override StoreCapabilities Capabilities => StoreCapabilities.Baseline
        | StoreCapabilities.Tags
        | StoreCapabilities.TimeToLive
        | StoreCapabilities.SizeLimits
        | StoreCapabilities.ComponentOverrides
        | StoreCapabilities.Sources
        | StoreCapabilities.TenantRemoval;

    /// <inheritdoc/>
    protected override ISemdisStore CreateStore(StoreCreationContext context)
    {
        try
        {
            return CreateInMemoryStore(context);
        }
        catch (FileNotFoundException ex) when (IsInMemoryAssembly(ex.FileName))
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.InMemoryAssemblyMissing, context.CacheName), ex);
        }
    }

    // The runtime reports the full name of the assembly, with its version after a comma. Under native AOT it reports only the simple name.
    private static bool IsInMemoryAssembly(string? fileName) =>
        string.Equals(fileName?.Split(',')[0], SemdisConstants.Assemblies.InMemory, StringComparison.Ordinal);

    // The runtime loads Semdis.InMemory when it compiles this method. Inlined, that would happen in the caller, before its try block starts.
    [MethodImpl(MethodImplOptions.NoInlining)]
#pragma warning disable CA1859 // Returning InMemoryStore would make the caller load the assembly too
    private ISemdisStore CreateInMemoryStore(StoreCreationContext context)
#pragma warning restore CA1859
    {
        StoreSettings settings = context.Settings;
        var storeOptions = new InMemoryStoreOptions
        {
            SimilarityThreshold = settings.SimilarityThreshold,
            ExactMatch = settings.ExactMatch,
            TimeToLive = settings.TimeToLive,
            MaxEntries = settings.MaxEntries,
            MaxBytes = settings.MaxBytes,
            MaxEntryBytes = settings.MaxEntryBytes,
            MaxTenantShare = settings.MaxTenantShare,
            KeepSources = settings.KeepSources,
            TimeProvider = context.TimeProvider,
        };

        if (context is not ComposedStoreCreationContext { Component: { Registry: { } registry } component })
        {
            return new InMemoryStore(storeOptions, new InMemoryStoreComponents { Normalizer = normalizerFactory?.Create(settings.ExactMatch) });
        }

        IVectorIndexFactory? vectorIndex = registry.VectorIndex?.Invoke(component);
        ISizeEstimator? sizeEstimator = registry.SizeEstimator?.Invoke(component);
        var components = new InMemoryStoreComponents
        {
            Normalizer = registry.Normalizer?.Invoke(component) ?? normalizerFactory?.Create(settings.ExactMatch),
            VectorIndexFactory = vectorIndex,
            EvictionPolicy = registry.EvictionPolicy?.Invoke(component),
            SizeEstimator = vectorIndex is null ? sizeEstimator : new IndexAwareSizeEstimator(sizeEstimator ?? new DefaultSizeEstimator(), vectorIndex),
            MatchGuard = registry.MatchGuard?.Invoke(component),
        };

        return new InMemoryStore(storeOptions, components);
    }
}
