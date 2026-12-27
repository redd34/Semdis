using System.Diagnostics.CodeAnalysis;
using Semdis.Storage.Qdrant.Constants;

namespace Semdis.Storage.Qdrant;

/// <summary>
/// Says which payload fields of your points are the parts of a source, for a <see cref="QdrantSourceMapper"/>. A field that is not named here becomes metadata,
/// and a cache saves only the metadata fields that its <c>Sources:MetadataFields</c> names.
/// </summary>
[Experimental(QdrantConstants.ExperimentalId)]
public class QdrantSourceMapperOptions
{
    /// <summary>
    /// Gets or sets the field with the id of the document. Set it when a document is split into several points, so that <c>RemoveBySourceAsync</c> finds the answers
    /// from any of them. A point without the field is refused. The default is <see langword="null"/>, which uses the id of the point.
    /// </summary>
    public string? IdField { get; set; }

    /// <summary>Gets or sets the field with a link to the document, or <see langword="null"/> for none.</summary>
    public string? UriField { get; set; }

    /// <summary>Gets or sets the field with the title, or <see langword="null"/> for none.</summary>
    public string? TitleField { get; set; }

    /// <summary>Gets or sets the field with the version of the document, or <see langword="null"/> for none.</summary>
    public string? VersionField { get; set; }

    /// <summary>Gets or sets the field with the text of the point, or <see langword="null"/> for none.</summary>
    public string? PassageField { get; set; }
}
