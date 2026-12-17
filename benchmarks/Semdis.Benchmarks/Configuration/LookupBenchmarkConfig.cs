using BenchmarkDotNet.Columns;
using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Diagnosers;
using BenchmarkDotNet.Jobs;

namespace Semdis.Benchmarks.Configuration;

/// <summary>Short job, memory diagnoser, and the median and 95th percentile columns the docs report.</summary>
public sealed class LookupBenchmarkConfig : ManualConfig
{
    public LookupBenchmarkConfig()
    {
        AddJob(Job.ShortRun);
        AddDiagnoser(MemoryDiagnoser.Default);
        AddColumn(StatisticColumn.Median, StatisticColumn.P95);
    }
}
