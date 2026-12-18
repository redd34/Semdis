using System.Reflection;
using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs every [Fact] of the conformance kit against a factory, in this process, and reports which ones fail.</summary>
internal static class ConformanceRunner
{
    private const string DynamicSkipPrefix = "$XunitDynamicSkip$";

    public static IReadOnlyList<string> FailedTests(Func<ISemdisStoreFactory> factory) => Run(factory).Failed;

    public static IReadOnlyList<string> SkippedTests(Func<ISemdisStoreFactory> factory) => Run(factory).Skipped;

    private static (List<string> Failed, List<string> Skipped) Run(Func<ISemdisStoreFactory> factory)
    {
        var failed = new List<string>();
        var skipped = new List<string>();
        IEnumerable<MethodInfo> facts = typeof(SemdisStoreConformanceTests)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.IsDefined(typeof(FactAttribute), inherit: false));

        foreach (MethodInfo fact in facts)
        {
            // The runner cannot await: an async kit test would return a Task here and count as passed before it ran.
            if (fact.ReturnType != typeof(void))
            {
                throw new NotSupportedException($"Kit test {fact.Name} returns {fact.ReturnType.Name}; ConformanceRunner only runs void tests.");
            }

            var suite = new DelegateConformanceSuite(factory);
            try
            {
                fact.Invoke(suite, null);
            }
            catch (TargetInvocationException ex) when (ex.InnerException?.Message.StartsWith(DynamicSkipPrefix, StringComparison.Ordinal) == true)
            {
                // Skipped because the factory does not report the capability: neither a pass nor a failure.
                skipped.Add(fact.Name);
            }
            catch (TargetInvocationException)
            {
                failed.Add(fact.Name);
            }
        }

        return (failed, skipped);
    }
}
