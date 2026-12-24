namespace Semdis;

/// <summary>What a cache saves of each source of an answer.</summary>
/// <remarks>
/// The configuration binder adds up names that are separated by commas. The values are chosen so that no sum is a defined value: such a setting
/// fails at startup and never saves more than was meant.
/// </remarks>
public enum SemdisSourceContent
{
    /// <summary>Nothing.</summary>
    None = 0,

    /// <summary>The id and the version.</summary>
    Ids = 1,

    /// <summary>Also the link, the title, where the answer cites the source, and the metadata fields that <see cref="SemdisSourceOptions.MetadataFields"/> names.</summary>
    References = 2,

    /// <summary>Also the passage.</summary>
    Passages = 4,
}
