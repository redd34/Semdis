namespace Semdis.Extensions.AI.Options;

/// <summary>What to do with requests that do not set a temperature.</summary>
public enum UnsetTemperaturePolicy
{
    /// <summary>Bypass: the provider default (often 1.0) is not known to be deterministic enough.</summary>
    Bypass = 0,

    /// <summary>Treat the request as eligible. The fingerprint still separates "unset" from explicit values.</summary>
    Allow = 1,
}
