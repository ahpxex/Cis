using System.Diagnostics;
using Cis.Reactive;

namespace Cis.Core.Tests;

/// <summary>
/// Tests that time work, and so must not run alongside others: the collection keeps this assembly's other tests off,
/// and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too.
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>How long the reactive graph takes over many values: in proportion to them, not to their square.</summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public class ReactiveBudgetTests(ITestOutputHelper output)
{
    /// <summary>
    /// A computed counting the flags of many items (a store's smart-list count) re-runs after one flag changes: before
    /// reads were matched by position it took 1.8 ms over a thousand items and 365 ms over sixteen thousand.
    /// </summary>
    [Fact]
    public void Re_running_over_many_sources_takes_time_in_proportion_to_them()
    {
        var small = Rerun(4_000);
        var large = Rerun(16_000);
        output.WriteLine($"Re-run over 4000 sources {small:F3} ms, over 16000 {large:F3} ms");
        SkipUnlessOptimized();
        Assert.True(large < 2, $"Re-running over sixteen thousand sources took {large:F3} ms, over 2 ms.");
        // Four times the sources, at most about four times the time (with room for the machine; a square is sixteen).
        Assert.True(large < small * 8 + 0.2, $"Four times the sources took {large / small:F1} times as long.");
    }

    /// <summary>The fastest of several re-runs of a computed reading <paramref name="count"/> flags, after one changes.</summary>
    private static double Rerun(int count)
    {
        var flags = Enumerable.Range(0, count).Select(i => new Signal<bool>(i % 2 == 0)).ToArray();
        using var done = new Computed<int>(() =>
        {
            var n = 0;
            foreach (var flag in flags)
            {
                if (flag.Value) n++;
            }
            return n;
        });
        var total = 0;
        // Watched, as a binding would watch it.
        using var binding = new Effect(() => total = done.Value);
        var best = double.MaxValue;
        var stopwatch = new Stopwatch();
        for (var i = 0; i < 40; i++)
        {
            stopwatch.Restart();
            flags[i % count].Value = !flags[i % count].Peek();
            best = Math.Min(best, stopwatch.Elapsed.TotalMilliseconds);
        }
        Assert.Equal(flags.Count(f => f.Peek()), total);
        return best;
    }

    /// <summary>An owner holding many children lets go of each, disposed on its own, in constant time.</summary>
    [Fact]
    public void Letting_go_of_many_owned_children_takes_time_in_proportion_to_them()
    {
        var small = Release(8_000);
        var large = Release(32_000);
        output.WriteLine($"Letting go of 8000 children {small:F3} ms, of 32000 {large:F3} ms");
        SkipUnlessOptimized();
        Assert.True(large < small * 8 + 0.5, $"Four times the children took {large / small:F1} times as long.");
    }

    private static double Release(int count)
    {
        var best = double.MaxValue;
        for (var round = 0; round < 3; round++)
        {
            var parent = new Owner();
            var children = Enumerable.Range(0, count).Select(_ => new Owner(parent)).ToArray();
            var stopwatch = Stopwatch.StartNew();
            // Oldest first, the order a list's items go in when it is cleared from the top.
            foreach (var child in children) child.Dispose();
            best = Math.Min(best, stopwatch.Elapsed.TotalMilliseconds);
            parent.Dispose();
        }
        return best;
    }

    private static void SkipUnlessOptimized()
    {
#if DEBUG
        // Unoptimized code takes several times as long: the work is checked, its time only in optimized builds.
        Assert.Skip("Budgets are timed in optimized builds: dotnet test -c Release.");
#endif
    }
}
