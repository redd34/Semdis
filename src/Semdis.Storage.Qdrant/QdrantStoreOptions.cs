using System.Diagnostics.CodeAnalysis;
using Semdis.Storage.Qdrant.Constants;

namespace Semdis.Storage.Qdrant;

/// <summary>Options of a <see cref="QdrantStore"/>.</summary>
[Experimental(QdrantConstants.ExperimentalId)]
public class QdrantStoreOptions
{
    /// <summary>
    /// Gets or sets the start of every collection name. A cache uses the collection <c>&lt;prefix&gt;&lt;cache&gt;</c> for its entries and
    /// <c>&lt;prefix&gt;&lt;cache&gt;$state</c> for its scope states. The prefix may hold ASCII letters, digits, '_' and '-'.
    /// The default is <c>semdis_</c>. The prefix is joined to the cache name with nothing between them, so on one server no prefix
    /// may be the start of another: <c>app_</c> with cache <c>eu_faq</c> and <c>app_eu_</c> with cache <c>faq</c> share their data.
    /// </summary>
    public string CollectionPrefix { get; set; } = QdrantConstants.Defaults.CollectionPrefix;

    /// <summary>
    /// Gets or sets whether the store creates its collections and payload indexes on first use. When <see langword="false"/> the
    /// collections must exist, with payload indexes if the server requires them and a write consistency factor no lower than the
    /// replication factor; otherwise the call throws. The default is <see langword="true"/>.
    /// </summary>
    public bool CreateCollections { get; set; } = QdrantConstants.Defaults.CreateCollections;
}
