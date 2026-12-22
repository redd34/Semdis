namespace Semdis.Tests.Metrics;

/// <summary>Tests that listen to the <c>Semdis</c> meter. The meter is process-wide, so they run alone: another test's listener would allocate on the measured thread.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public static class MetricsGroup
{
    public const string Name = "Semdis metrics";
}
