namespace Semdis.Abstractions.Results;

/// <summary>A part of the answer that cites a source, in UTF-16 characters from the start of the answer.</summary>
/// <param name="Start">The first character.</param>
/// <param name="End">The character after the last one.</param>
[System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Auto)]
public readonly record struct CachedSourceSpan(int Start, int End);
