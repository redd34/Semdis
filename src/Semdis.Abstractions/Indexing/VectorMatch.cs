using Semdis.Abstractions.Interfaces;

namespace Semdis.Abstractions.Indexing;

/// <summary>The best slot found by an <see cref="IVectorIndex"/> and its cosine similarity.</summary>
/// <param name="Slot">The slot of the best vector.</param>
/// <param name="Score">The cosine similarity.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct VectorMatch(int Slot, float Score);
