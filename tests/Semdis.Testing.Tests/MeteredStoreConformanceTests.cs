using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Stores;
using Semdis.Telemetry;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs the conformance kit against a measured store: metrics must not change how a store behaves.</summary>
public sealed class MeteredStoreConformanceTests : SemdisStoreConformanceTests
{
    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new MeteredFactory();

    private sealed class MeteredFactory : SemdisStoreFactoryBase
    {
        private readonly InMemoryStoreFactory _inner = new();

        public override StoreCapabilities Capabilities => _inner.Capabilities;

        protected override ISemdisStore CreateStore(StoreCreationContext context) =>
            new MetricsStoreDecorator().Decorate(context, Capabilities, _inner.Create(context));
    }
}
