using Microsoft.Extensions.AI;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>A trusted provider adapter: declares provider-specific knobs safe to ignore for isolation. It must contribute their values to the fingerprint.</summary>
public interface IChatProviderAdapter : IFingerprintContributor
{
    /// <summary>Determines whether this adapter applies to a client.</summary>
    /// <param name="metadata">The client metadata, if any.</param>
    /// <returns><see langword="true"/> when it applies.</returns>
    bool AppliesTo(ChatClientMetadata? metadata);

    /// <summary>Determines whether an additional property key is trusted.</summary>
    /// <param name="key">The key.</param>
    /// <returns><see langword="true"/> when trusted.</returns>
    bool TrustsAdditionalProperty(string key);

    /// <summary>Determines whether the raw representation factory of these options is trusted.</summary>
    /// <param name="options">The options.</param>
    /// <returns><see langword="true"/> when trusted.</returns>
    bool TrustsRawRepresentationFactory(ChatOptions options);

    /// <summary>Determines whether the raw representation of a message or content item is trusted, meaning it carries nothing that changes the answer or this adapter contributes it to the fingerprint.</summary>
    /// <param name="rawRepresentation">The raw representation.</param>
    /// <returns><see langword="true"/> when trusted. The default is <see langword="false"/>.</returns>
    bool TrustsRawRepresentation(object rawRepresentation) => false;
}
