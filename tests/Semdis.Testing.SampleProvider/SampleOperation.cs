namespace Semdis.Testing.SampleProvider;

/// <summary>The calls a <see cref="SampleDatabase"/> receives.</summary>
public enum SampleOperation
{
    /// <summary>The schema check.</summary>
    Initialize,

    /// <summary>A read of a scope state.</summary>
    ReadState,

    /// <summary>A compare-and-swap of a scope state.</summary>
    WriteState,

    /// <summary>A read of one record.</summary>
    ReadRecord,

    /// <summary>A guarded upsert of one record.</summary>
    WriteRecord,

    /// <summary>A delete of records by entry id.</summary>
    DeleteRecords,

    /// <summary>A listing of records.</summary>
    ListRecords,
}
