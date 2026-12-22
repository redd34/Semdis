using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Interfaces;

/// <summary>Creates one <see cref="IVectorIndex"/> per scope partition.</summary>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public interface IVectorIndexFactory
{
    /// <summary>Creates an empty index for vectors of <paramref name="dimensions"/> components.</summary>
    /// <param name="dimensions">The vector length.</param>
    /// <returns>A new index.</returns>
    IVectorIndex Create(int dimensions);

    /// <summary>
    /// Gets the memory an index keeps for each vector besides the vector itself, so the store can count it against its byte limits.
    /// The default is 0. A factory that wraps another one should forward the call.
    /// </summary>
    /// <param name="dimensions">The vector length.</param>
    /// <returns>The bytes per vector; the same value on every call.</returns>
    long EstimateBytesPerVector(int dimensions) => 0;
}
