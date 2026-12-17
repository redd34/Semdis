using System.Reflection;

namespace Semdis.Extensions.AI.Interfaces;

/// <summary>The <c>ChatOptions</c> properties this version of Semdis has made a decision about, and a way to find the ones it has not.</summary>
public interface IChatOptionsPropertyCatalog
{
    /// <summary>Gets the names of the properties that are hashed into the fingerprint or covered by a bypass rule.</summary>
    IReadOnlyList<string> Known { get; }

    /// <summary>Gets the public readable properties of an options type that are not in <see cref="Known"/>.</summary>
    /// <param name="optionsType">The options type, which may derive from <c>ChatOptions</c>.</param>
    /// <returns>The unknown properties.</returns>
    PropertyInfo[] UnknownOf(Type optionsType);
}
