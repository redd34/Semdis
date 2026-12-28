using System.Globalization;
using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Matching;
using Semdis.Abstractions.Stores;
using Semdis.Concurrency;
using Semdis.Constants;
using Semdis.Embeddings;
using Semdis.Interfaces;
using Semdis.Stores;

namespace Semdis.Composition;

/// <summary>The single composition root: both the DI and the non-DI path end here.</summary>
/// <param name="normalizerFactory">Builds the default question normalizer; used by the built-in in-memory store factory when none is injected.</param>
/// <param name="embedderResolver">Resolves the embedder of a cache.</param>
/// <param name="defaultStoreFactory">The store factory used when a cache does not choose one. <see langword="null"/> means the in-memory store.</param>
/// <param name="capabilityValidator">Checks that the store supports the cache settings. <see langword="null"/> means <see cref="StoreCapabilityValidator"/>.</param>
/// <param name="storeDecorators">Wrap each new store, in this order. <see langword="null"/> or empty leaves every store as its factory made it.</param>
/// <param name="embedderDecorators">Wrap each resolved embedder, in this order. <see langword="null"/> or empty leaves every embedder as it was resolved.</param>
public class CacheComposer(
    IQuestionNormalizerFactory? normalizerFactory = null,
    IEmbedderResolver? embedderResolver = null,
    ISemdisStoreFactory? defaultStoreFactory = null,
    IStoreCapabilityValidator? capabilityValidator = null,
    IEnumerable<ISemdisStoreDecorator>? storeDecorators = null,
    IEnumerable<IEmbedderDecorator>? embedderDecorators = null) : ICacheComposer
{
    private readonly IEmbedderResolver _embedderResolver = embedderResolver ?? new EmbedderResolver();
    private readonly ISemdisStoreFactory _defaultStoreFactory = defaultStoreFactory ?? new InMemoryStoreFactory(normalizerFactory);
    private readonly IStoreCapabilityValidator _capabilityValidator = capabilityValidator ?? new StoreCapabilityValidator();
    private readonly ISemdisStoreDecorator[] _storeDecorators = storeDecorators?.ToArray() ?? [];
    private readonly IEmbedderDecorator[] _embedderDecorators = embedderDecorators?.ToArray() ?? [];

    /// <inheritdoc/>
    public virtual SemdisCache Compose(CacheBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        SemdisCacheOptions options = context.Options;
        IComponentRegistry registry = context.Registry;
        var component = new ComponentContext(context.Name, context.Services, context.TimeProvider, options) { Registry = registry };

        IEmbedder embedder = _embedderResolver.Resolve(context, component);
        foreach (IEmbedderDecorator decorator in _embedderDecorators)
        {
            embedder = decorator.Decorate(component, embedder)
                ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.EmbedderDecoratorReturnedNull, context.Name, decorator.GetType().Name));
        }

        var settings = new StoreSettings(
            options.SimilarityThreshold ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.SimilarityThresholdRequired, context.Name)),
            options.ExactMatch,
            options.TimeToLive,
            options.Limits.MaxEntries,
            options.Limits.MaxBytes,
            options.Limits.MaxEntryBytes)
        {
            KeepSources = options.Sources.Save != SemdisSourceContent.None,
            MaxTenantShare = options.Limits.MaxTenantShare,
        };

        ISemdisStoreFactory storeFactory = registry.StoreFactory is { } selectStoreFactory
            ? selectStoreFactory(component) ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.StoreFactorySelectorReturnedNull, context.Name))
            : _defaultStoreFactory;
        _capabilityValidator.Validate(context.Name, options, registry, storeFactory);

        var storeContext = new ComposedStoreCreationContext(context.Name, settings, embedder.Identity, context.Services, context.TimeProvider, component);
        ISemdisStore store = Guard(storeFactory.Create(storeContext), storeFactory.Capabilities, component);
        foreach (ISemdisStoreDecorator decorator in _storeDecorators)
        {
            store = decorator.Decorate(storeContext, storeFactory.Capabilities, store)
                ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.StoreDecoratorReturnedNull, context.Name, decorator.GetType().Name));
        }

        return new SemdisCache(context.Name, store, embedder)
        {
            KeepsSources = settings.KeepSources,
            RemovesBySource = settings.KeepSources && options.Sources.AllowRemovalBySource,
            ThrowOnCacheFailure = options.ThrowOnCacheFailure,
            OnCacheFailure = options.OnCacheFailure,
            SharedCalls = options.ShareConcurrentMisses ? CreateSharedCalls(component, storeFactory.Capabilities) : null,
        };
    }

    // The normalizer the store compares questions with. A store without component overrides, such as every database store, always uses the
    // default one: a coarser normalizer here would give a caller the answer to a question that the store keeps apart.
    private SharedCalls CreateSharedCalls(ComponentContext component, StoreCapabilities capabilities)
    {
        IQuestionNormalizerFactory factory = capabilities.HasFlag(StoreCapabilities.ComponentOverrides) && normalizerFactory is not null
            ? normalizerFactory
            : new QuestionNormalizerFactory();
        IQuestionNormalizer normalizer = component.Registry?.Normalizer?.Invoke(component) ?? factory.Create(component.Options.ExactMatch);
        _ = normalizer.GetStorageKey(component.CacheName); // a normalizer without storage keys fails here, not on the first miss
        return new SharedCalls(normalizer);
    }

    // Closest to the store, so every write passes it and the decorators see what it refused. A cache that needs no guard gets none.
    private static ISemdisStore Guard(ISemdisStore store, StoreCapabilities capabilities, ComponentContext component)
    {
        SemdisCacheOptions options = component.Options;
        long? maxEntryBytes = capabilities.HasFlag(StoreCapabilities.SizeLimits) ? null : options.Limits.MaxEntryBytes;
        if (options.Sources.Save == SemdisSourceContent.None)
        {
            return maxEntryBytes is null ? store : new SourceGuardStore(component.CacheName, store, options.Sources, policy: null, maxEntryBytes);
        }

        ISourcePolicy? policy = component.Registry?.SourcePolicy is { } create
            ? create(component) ?? throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.SourcePolicyNull, component.CacheName))
            : null;
        return new SourceGuardStore(component.CacheName, store, options.Sources, policy, maxEntryBytes);
    }
}
