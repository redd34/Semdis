using System.Runtime.InteropServices;

namespace Semdis.InMemory.Indexing;

/// <summary>A node of a graph and how well it matches the vector in question.</summary>
/// <param name="Score">The raw score; higher is better.</param>
/// <param name="Node">The node.</param>
[StructLayout(LayoutKind.Auto)]
internal readonly record struct ScoredNode(float Score, int Node);
