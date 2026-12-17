using Semdis.Abstractions.Interfaces;

namespace Semdis.Testing.Interfaces;

/// <summary>The one thing a store provider supplies to run the conformance kit: the factory under test.</summary>
public interface IStoreConformanceSuite
{
    /// <summary>Creates the store factory to test. It is called once per test, so each test gets a fresh store.</summary>
    /// <returns>The factory.</returns>
    ISemdisStoreFactory CreateFactory();
}
