namespace Semdis.Interfaces;

/// <summary>A cache builder as the registrations see it: its name and the component registry it filled.</summary>
public interface IRegisteredCacheBuilder
{
    /// <summary>Gets the cache name.</summary>
    string Name { get; }

    /// <summary>Gets the per-cache registrations.</summary>
    IComponentRegistry Registry { get; }
}
