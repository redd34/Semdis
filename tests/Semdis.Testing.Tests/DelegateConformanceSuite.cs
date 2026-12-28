using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>The kit, bound to any factory by a delegate. The runner creates one per kit test. It is internal, so xunit does not run it as a suite of its own.</summary>
internal sealed class DelegateConformanceSuite(Func<ISemdisStoreFactory> factory, bool sharesData, bool severalCandidates) : SemdisStoreConformanceTests
{
    protected override bool SharesDataBetweenStores => sharesData;

    protected override bool FindsSeveralCandidates => severalCandidates;

    public override ISemdisStoreFactory CreateFactory() => factory();
}
