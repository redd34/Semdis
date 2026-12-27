namespace Semdis;

/// <summary>Size limits of one cache. <see langword="null"/> means unlimited.</summary>
public class SemdisLimitsOptions
{
    /// <summary>Gets or sets the most entries held.</summary>
    public int? MaxEntries { get; set; }

    /// <summary>Gets or sets the most estimated bytes held.</summary>
    public long? MaxBytes { get; set; }

    /// <summary>Gets or sets the largest single entry, in bytes. It works with every store: the in-memory store estimates memory, and for a database store it is the size of the text, the vector and the sources.</summary>
    public long? MaxEntryBytes { get; set; }

    /// <summary>
    /// Gets or sets the largest share of <see cref="MaxEntries"/> and <see cref="MaxBytes"/> that the entries of one tenant may hold, over all its
    /// scopes: above 0 and at most 1. A tenant over it evicts its own entries. It is a cap, not a reservation. It needs one of the two limits.
    /// </summary>
    public double? MaxTenantShare { get; set; }
}
