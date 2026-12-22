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

    /// <summary>
    /// Determines whether the adapter vouches for a <see cref="ChatOptions"/> property that Semdis does not know, such as one a derived options type adds.
    /// Without a voucher a request that sets such a property bypasses the cache as <c>unknown_options</c>.
    /// </summary>
    /// <remarks>
    /// Return <see langword="true"/> only when <see cref="IFingerprintContributor.Contribute"/> writes into the fingerprint everything about that value that can change the answer,
    /// or the value can never change it. Return <see langword="false"/> for any value the adapter cannot write in full. A wrong <see langword="true"/> gives a caller
    /// the answer of a different request.
    /// </remarks>
    /// <param name="options">The options of the request.</param>
    /// <param name="propertyName">The name of the property. It is asked only when the property is set.</param>
    /// <returns><see langword="true"/> when vouched for. The default is <see langword="false"/>.</returns>
    bool TrustsOptionsProperty(ChatOptions options, string propertyName) => false;
}
