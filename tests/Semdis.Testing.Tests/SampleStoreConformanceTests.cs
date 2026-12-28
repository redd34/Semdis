using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;
using Semdis.Testing.SampleProvider;

namespace Semdis.Testing.Tests;

/// <summary>Runs the whole conformance kit against the asynchronous sample provider: every kit test passes or skips for a capability it does not report.</summary>
public sealed class SampleStoreConformanceTests : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => true;

    protected override bool FindsSeveralCandidates => true;

    // One database for the test's factory, so two stores of one cache share it.
    public override ISemdisStoreFactory CreateFactory() => new SampleStoreFactory();
}
