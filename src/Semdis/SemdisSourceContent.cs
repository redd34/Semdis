namespace Semdis;

/// <summary>What a cache saves of each source of an answer.</summary>
public enum SemdisSourceContent
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>The id and the version.</summary>
    Ids = 1,

    /// <summary>Also the link, the title, where the answer cites the source, and the metadata fields that <see cref="SemdisSourceOptions.MetadataFields"/> names.</summary>
    References = 2,

    /// <summary>Also the passage.</summary>
    Passages = 3,
}
