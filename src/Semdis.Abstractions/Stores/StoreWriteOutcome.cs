using System.Diagnostics.CodeAnalysis;
using Semdis.Abstractions.Constants;

namespace Semdis.Abstractions.Stores;

/// <summary>What the guarded record write of a <see cref="SemdisStoreBase"/> provider did.</summary>
[Experimental(AbstractionsConstants.Diagnostics.ExperimentalId)]
public enum StoreWriteOutcome
{
    /// <summary>There was no record for this scope and key, and the record was written.</summary>
    Inserted = 0,

    /// <summary>A record for this scope and key was there, and the record replaced it.</summary>
    Replaced = 1,

    /// <summary>A record written under a newer scope version is there, so this one is not stored.</summary>
    Superseded = 2,
}
