namespace Semdis.InMemory.Tests;

/// <summary>Measures what code allocates on the current thread.</summary>
internal static class Allocations
{
    /// <summary>
    /// The least of several runs, because a garbage collection, which any other test can cause, disturbs a single one: it closes the allocation
    /// buffer of this thread and counts the unused rest as allocated, and it may empty the shared array pool, which the next run then fills
    /// again. What the code itself allocates is in every run.
    /// </summary>
    /// <param name="action">The code to measure. It runs several times.</param>
    /// <returns>The bytes allocated.</returns>
    public static long LeastBy(Action action)
    {
        long least = long.MaxValue;
        for (int run = 0; run < 5; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            action();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        return least;
    }
}
