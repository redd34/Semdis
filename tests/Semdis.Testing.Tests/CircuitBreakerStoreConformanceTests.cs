using Semdis.Abstractions.Interfaces;
using Semdis.Abstractions.Stores;
using Semdis.Resilience;
using Semdis.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs the conformance kit against a store behind a circuit breaker: a healthy store must behave the same with one.</summary>
public sealed class CircuitBreakerStoreConformanceTests : SemdisStoreConformanceTests
{
    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new BreakerFactory();

    private sealed class BreakerFactory : SemdisStoreFactoryBase
    {
        private readonly InMemoryStoreFactory _inner = new();

        public override StoreCapabilities Capabilities => _inner.Capabilities;

        protected override ISemdisStore CreateStore(StoreCreationContext context) =>
            new CircuitBreakerStore(_inner.Create(context), context.CacheName, new SemdisCircuitBreakerOptions { FailureThreshold = 1 }, context.TimeProvider);
    }
}
