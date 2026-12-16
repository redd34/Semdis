namespace Semdis;

/// <summary>Size limits of one cache. <see langword="null"/> means unlimited.</summary>
public sealed class SemdisLimitsOptions
{
    /// <summary>Gets or sets the most entries held.</summary>
    public int? MaxEntries { get; set; }

    /// <summary>Gets or sets the most estimated bytes held.</summary>
    public long? MaxBytes { get; set; }

    /// <summary>Gets or sets the largest single entry.</summary>
    public long? MaxEntryBytes { get; set; }
}
