using System.Diagnostics.CodeAnalysis;

namespace Semdis;

/// <summary>Creates one <see cref="IVectorIndex"/> per scope partition.</summary>
[Experimental("SEMDIS001")]
public interface IVectorIndexFactory
{
    /// <summary>Creates an empty index for vectors of <paramref name="dimensions"/> components.</summary>
    /// <param name="dimensions">The vector length.</param>
    /// <returns>A new index.</returns>
    IVectorIndex Create(int dimensions);
}
