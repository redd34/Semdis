using System.Runtime.InteropServices;

namespace Semdis.Calibration;

/// <summary>A question that matched a stored one by meaning, and whether that was right.</summary>
/// <param name="Similarity">The similarity of the two questions, as the cache reported it.</param>
/// <param name="IsRight">Whether the stored answer also answers the new question.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct LabelledMatch(float Similarity, bool IsRight);
