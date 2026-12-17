using Semdis.Abstractions.Results;
using Semdis.Benchmarks.Constants;

namespace Semdis.Benchmarks.Data;

/// <summary>Setup-time checks that a benchmark times the path its name says (a hit or a miss).</summary>
internal static class BenchmarkChecks
{
    internal static void ExpectHit(string benchmark, CacheLookupResult result) => Expect(benchmark, result, expectHit: true);

    internal static void ExpectMiss(string benchmark, CacheLookupResult result) => Expect(benchmark, result, expectHit: false);

    private static void Expect(string benchmark, CacheLookupResult result, bool expectHit)
    {
        if (result.IsHit == expectHit)
        {
            return;
        }

        string expected = expectHit ? BenchmarkConstants.Messages.Hit : BenchmarkConstants.Messages.Miss;
        string actual = result.IsHit ? BenchmarkConstants.Messages.Hit : BenchmarkConstants.Messages.Miss;
        throw new InvalidOperationException(
            $"{BenchmarkConstants.Messages.UnexpectedResult} Benchmark '{benchmark}' expected a {expected} but got a {actual}.");
    }
}
