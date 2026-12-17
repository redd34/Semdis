using Semdis.Extensions.AI.Eligibility;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>Adds application- or provider-specific fields to the request fingerprint.</summary>
public interface IFingerprintContributor
{
    /// <summary>Gets a unique name. Contributors are applied in ordinal name order.</summary>
    string Name { get; }

    /// <summary>Writes the fields. Must be deterministic: the same request gives the same fields on every run and machine.</summary>
    /// <param name="request">The request.</param>
    /// <param name="writer">The writer.</param>
    void Contribute(ChatRequestView request, IFingerprintWriter writer);
}
