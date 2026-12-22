using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Semdis.Abstractions.Embeddings;
using Semdis.Abstractions.Interfaces;
using Semdis.Composition;
using Semdis.Constants;
using Semdis.Interfaces;

namespace Semdis.Embeddings;

/// <summary>Finds the embedder of a cache. First match wins; failures name the cache and list what was tried.</summary>
public class EmbedderResolver : IEmbedderResolver
{
    /// <inheritdoc/>
    public virtual IEmbedder Resolve(CacheBuildContext context, ComponentContext component)
    {
        IComponentRegistry registry = context.Registry;
        if (registry.Embedder is { } explicitEmbedder)
        {
            return explicitEmbedder(component);
        }

        IEmbeddingGenerator<string, Embedding<float>> generator = ResolveGenerator(context);
        EmbeddingGeneratorMetadata? metadata = generator.GetService<EmbeddingGeneratorMetadata>();
        SemdisEmbeddingOptions embedding = context.Options.Embedding;

        string? modelId = embedding.ModelId ?? metadata?.DefaultModelId;
        int? dimensions = embedding.Dimensions ?? metadata?.DefaultModelDimensions;
        if (embedding.ModelId is { } cm && metadata?.DefaultModelId is { } mm && !string.Equals(cm, mm, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"Cache '{context.Name}': Embedding:ModelId '{cm}' conflicts with the generator's model '{mm}'.");
        }

        if (embedding.Dimensions is { } cd && metadata?.DefaultModelDimensions is { } md && cd != md)
        {
            throw new InvalidOperationException($"Cache '{context.Name}': Embedding:Dimensions {cd} conflicts with the generator's {md}.");
        }

        if (string.IsNullOrWhiteSpace(modelId))
        {
            throw new InvalidOperationException($"Cache '{context.Name}': the embedding model id is unknown. Set Embedding:ModelId or use a generator that reports metadata. The model id is part of the scope and is never guessed.");
        }

        return dimensions is > 0
            ? new MeaiEmbedder(generator, new EmbedderIdentity(modelId, dimensions.Value))
            : throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture, SemdisConstants.Messages.EmbeddingDimensionsUnknown, context.Name, modelId));
    }

    private static IEmbeddingGenerator<string, Embedding<float>> ResolveGenerator(CacheBuildContext context)
    {
        IComponentRegistry registry = context.Registry;
        IServiceProvider? services = context.Services;
        if (registry.Generator is { } factory)
        {
            return factory(services);
        }

        object? key = registry.GeneratorKey ?? context.Options.Embedding.GeneratorKey;
        if (key is not null)
        {
            return services?.GetKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(key)
                ?? throw new InvalidOperationException($"Cache '{context.Name}': no IEmbeddingGenerator registered with key '{key}'.");
        }

        IEmbeddingGenerator<string, Embedding<float>>? found =
            services?.GetKeyedService<IEmbeddingGenerator<string, Embedding<float>>>(context.Name)
            ?? services?.GetService<IEmbeddingGenerator<string, Embedding<float>>>();
        return found ?? throw new InvalidOperationException(
            $"Cache '{context.Name}': no embedder found. Tried: UseEmbedder, UseEmbeddingGenerator, an explicit key, a generator keyed '{context.Name}', an unkeyed IEmbeddingGenerator<string, Embedding<float>>. Register one, e.g. services.AddKeyedSingleton(\"{context.Name}\", generator).");
    }
}
