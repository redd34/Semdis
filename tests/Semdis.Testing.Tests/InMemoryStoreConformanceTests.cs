using Semdis.Abstractions.Interfaces;
using Semdis.Stores;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs the whole conformance kit against the real in-memory store: every kit test must pass.</summary>
public sealed class InMemoryStoreConformanceTests : SemdisStoreConformanceTests
{
    protected override bool FindsSeveralCandidates => true;

    public override ISemdisStoreFactory CreateFactory() => new InMemoryStoreFactory();
}
