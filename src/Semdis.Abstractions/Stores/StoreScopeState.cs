using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Stores;

/// <summary>What <see cref="SemdisStoreBase"/> keeps for one scope: which entries have been invalidated. A provider stores one per scope and never deletes, expires or evicts it.</summary>
/// <param name="Version">The scope version. It rises by one with every write, and is what the compare-and-swap tests.</param>
/// <param name="Data">Text that only <see cref="SemdisStoreBase"/> reads. A provider stores it and returns it unchanged.</param>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public sealed record StoreScopeState(long Version, string Data);
