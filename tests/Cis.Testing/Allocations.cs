namespace Cis.Testing;

/// <summary>Measures what code allocates in a steady state.</summary>
public static class Allocations
{
    /// <summary>
    /// The bytes <paramref name="action"/> allocates on the calling thread: the fewest of a few attempts that no full
    /// collection ran during.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The runtime's count for the thread (<see cref="GC.GetAllocatedBytesForCurrentThread"/>) grows by several
    /// kilobytes more than the thread allocates, a little under the 8 KB the runtime hands a thread to allocate in at a
    /// time, when a full (gen 2) collection runs during the measurement, as if the unused rest of the thread's
    /// allocation context were counted when the collection takes it back. Collections of the younger generations
    /// alone don't do it. Run alone, a test sees no full collection; run with the whole suite, other tests' full
    /// collections (<see cref="GC.Collect()"/>, to check what was let go of) come often enough that, measured on
    /// Windows, every one of four attempts of 200 frames of a screen recording that allocates 16 000 bytes counted
    /// 7.6 to 38 KB more, each one that a full collection ran during, and those with only younger collections exactly
    /// 16 000. So an attempt a full collection ran during is not taken while there are others: up to
    /// <see cref="ExtraAttempts"/> more are made to get <paramref name="attempts"/> without one, and the fewest of all
    /// is given only if none was without one.
    /// </para>
    /// <para>
    /// Code that allocates does so on every attempt, so the fewest is what it allocates, as long as each attempt spans
    /// enough calls to reach an allocation that comes only every so often (when a buffer grows, or a cache cycles):
    /// repeat the work inside <paramref name="action"/>.
    /// </para>
    /// </remarks>
    public static long Measure(Action action, int attempts = 4) => Measure(action, setup: null, attempts);

    /// <summary>How many attempts beyond those asked for are made to get attempts no full collection ran during.</summary>
    public const int ExtraAttempts = 16;

    /// <summary>
    /// As <see cref="Measure(Action, int)"/>, running <paramref name="setup"/> before each attempt without counting what
    /// it allocates: to put back, every time, a state the first attempt would otherwise repair for the rest.
    /// </summary>
    public static long Measure(Action action, Action? setup, int attempts = 4)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(attempts);
        // The fewest of the attempts no full collection ran during, and of all of them.
        var fewest = long.MaxValue;
        var fewestOfAll = long.MaxValue;
        var clean = 0;
        // A collection only adds to the count, so an attempt that counted nothing allocated nothing.
        for (var made = 0; clean < attempts && made < attempts + ExtraAttempts && fewestOfAll > 0; made++)
        {
            setup?.Invoke();
            var fullCollections = GC.CollectionCount(2);
            var before = GC.GetAllocatedBytesForCurrentThread();
            action();
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            fewestOfAll = Math.Min(fewestOfAll, allocated);
            if (GC.CollectionCount(2) != fullCollections) continue;
            clean++;
            fewest = Math.Min(fewest, allocated);
        }
        return fewestOfAll == 0 ? 0 : clean > 0 ? fewest : fewestOfAll;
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
