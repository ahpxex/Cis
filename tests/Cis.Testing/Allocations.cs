namespace Cis.Testing;

/// <summary>Measures what code allocates in a steady state.</summary>
public static class Allocations
{
    /// <summary>
    /// The bytes <paramref name="action"/> allocates on the calling thread: the fewest of a few attempts.
    /// </summary>
    /// <remarks>
    /// The runtime's count for the thread (<see cref="GC.GetAllocatedBytesForCurrentThread"/>) now and then grows by
    /// several kilobytes, a little under the 8 KB the runtime hands a thread to allocate in, while nothing is allocated:
    /// about once in four thousand calls of code that allocates nothing, with no GC counted on the thread, while other
    /// threads allocate and collect (as other tests do), as if the unused rest of the thread's allocation context were
    /// counted when the runtime takes it back. The Metal renderer's frame test saw it too. Code that allocates does so
    /// on every attempt, so the fewest is what it allocates, as long as each attempt spans enough calls to reach an
    /// allocation that comes only every so often (when a buffer grows, or a cache cycles): repeat the work inside
    /// <paramref name="action"/>.
    /// </remarks>
    public static long Measure(Action action, int attempts = 4) => Measure(action, setup: null, attempts);

    /// <summary>
    /// As <see cref="Measure(Action, int)"/>, running <paramref name="setup"/> before each attempt without counting what
    /// it allocates: to put back, every time, a state the first attempt would otherwise repair for the rest.
    /// </summary>
    public static long Measure(Action action, Action? setup, int attempts = 4)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempts);
        var fewest = long.MaxValue;
        for (var i = 0; i < attempts && fewest > 0; i++)
        {
            setup?.Invoke();
            var before = GC.GetAllocatedBytesForCurrentThread();
            action();
            fewest = Math.Min(fewest, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        return fewest;
    }

    /// <summary>
    /// Skips the rest of the test in unoptimized (Debug) builds, where a steady state that allocates nothing in
    /// optimized code still allocates: call it just before asserting that code reading the text engine's tables
    /// allocates nothing.
    /// </summary>
    /// <remarks>
    /// Those tables are spans over constant data (<c>ReadOnlySpan&lt;int&gt;</c> properties of generated code). Optimized
    /// code reads them in place; unoptimized code gets each through a field handle, and the runtime allocates a handle
    /// object (72 bytes) every time, so code that looks characters up allocates in proportion to the text.
    /// </remarks>
    public static void SkipUnlessOptimized()
    {
#if DEBUG
        Xunit.Assert.Skip("Unoptimized code allocates a field handle for every read of a span over constant data; this is checked in optimized builds: dotnet test -c Release.");
#endif
    }
}
