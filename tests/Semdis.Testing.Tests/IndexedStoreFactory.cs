using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Composition;
using Semdis.Stores;

namespace Semdis.Testing.Tests;

/// <summary>Creates in-memory stores with the given vector index.</summary>
internal sealed class IndexedStoreFactory(IVectorIndexFactory index) : InMemoryStoreFactory
{
    protected override ISemdisStore CreateStore(StoreCreationContext context)
    {
        var registry = new ComponentRegistry { VectorIndex = _ => index };
        var component = new ComponentContext(context.CacheName, context.Services, context.TimeProvider, new SemdisCacheOptions()) { Registry = registry };
        return base.CreateStore(new ComposedStoreCreationContext(context.CacheName, context.Settings, context.Embedder, context.Services, context.TimeProvider, component));
    }
}
