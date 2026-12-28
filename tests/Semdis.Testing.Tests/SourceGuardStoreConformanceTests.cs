using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs the conformance kit against a guarded store: the guard must not change how a store behaves for what the cache saves.</summary>
public sealed class SourceGuardStoreConformanceTests : SemdisStoreConformanceTests
{
    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new GuardedFactory();

    private sealed class GuardedFactory : SemdisStoreFactoryBase
    {
        private readonly InMemoryStoreFactory _inner = new();

        public override StoreCapabilities Capabilities => _inner.Capabilities;

        protected override ISemdisStore CreateStore(StoreCreationContext context)
        {
            var options = new SemdisSourceOptions
            {
                Save = SemdisSourceContent.Passages,
                AllowRemovalBySource = false,
                MetadataFields = { "page", "id", "price", "tags", "nested", "none", "text" },
            };
            return new SourceGuardStore(context.CacheName, _inner.Create(context), options);
        }
    }
}
