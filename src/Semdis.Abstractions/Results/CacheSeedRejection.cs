using System.Runtime.InteropServices;

namespace Semdis.Abstractions.Results;

/// <summary>A question whose entry was refused while loading many.</summary>
/// <param name="Question">The question.</param>
/// <param name="Status">Why it was refused.</param>
/// <param name="Reason">A short code that says more, as in <see cref="StoreResult.Reason"/>, or <see langword="null"/>.</param>
[StructLayout(LayoutKind.Auto)]
public readonly record struct CacheSeedRejection(string Question, StoreStatus Status, string? Reason);
