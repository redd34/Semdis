using System.Reflection;
using Semdis.Abstractions.Interfaces;
using Semdis.Testing.Conformance;

namespace Semdis.Testing.Tests;

/// <summary>Runs every [Fact] of the conformance kit against a factory, in this process, and reports which ones fail.</summary>
internal static class ConformanceRunner
{
    private const string DynamicSkipPrefix = "$XunitDynamicSkip$";

    public static async Task<IReadOnlyList<string>> FailedTests(Func<ISemdisStoreFactory> factory, bool sharesData = false, bool severalCandidates = false) => (await Run(factory, sharesData, severalCandidates)).Failed;

    public static async Task<IReadOnlyList<string>> SkippedTests(Func<ISemdisStoreFactory> factory, bool sharesData = false, bool severalCandidates = false) => (await Run(factory, sharesData, severalCandidates)).Skipped;

    private static async Task<(List<string> Failed, List<string> Skipped)> Run(Func<ISemdisStoreFactory> factory, bool sharesData, bool severalCandidates)
    {
        var failed = new List<string>();
        var skipped = new List<string>();
        IEnumerable<MethodInfo> facts = typeof(SemdisStoreConformanceTests)
            .GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.IsDefined(typeof(FactAttribute), inherit: false));

        foreach (MethodInfo fact in facts)
        {
            // The runner awaits a Task; any other awaitable would count as passed before it ran.
            if (fact.ReturnType != typeof(void) && fact.ReturnType != typeof(Task))
            {
                throw new NotSupportedException($"Kit test {fact.Name} returns {fact.ReturnType.Name}; ConformanceRunner only runs void and Task tests.");
            }

            var suite = new DelegateConformanceSuite(factory, sharesData, severalCandidates);
            Exception? error = null;
            try
            {
                if (fact.Invoke(suite, null) is Task running)
                {
                    await running;
                }
            }
            catch (TargetInvocationException ex)
            {
                error = ex.InnerException ?? ex;
            }
            catch (Exception ex)
            {
                error = ex; // an async test faults its task instead of throwing from Invoke
            }

            if (error is null)
            {
                continue;
            }

            if (error.Message.StartsWith(DynamicSkipPrefix, StringComparison.Ordinal))
            {
                // Skipped because the factory does not report the capability: neither a pass nor a failure.
                skipped.Add(fact.Name);
            }
            else
            {
                failed.Add(fact.Name);
            }
        }

        return (failed, skipped);
    }
}
