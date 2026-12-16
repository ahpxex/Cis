using Cis.Testing;

namespace Cis.Core.Tests;

/// <summary>
/// The steady-state allocation measure the other tests use (<see cref="Allocations.Measure(Action, int)"/>): attempts a
/// full collection ran during are passed over while there are others, as the runtime counts more than was allocated in
/// them. A collection is made to run here by the action itself, and the attempts it runs in made to allocate more, as
/// if the runtime had counted more.
/// </summary>
public sealed class AllocationsTests
{
    // Where the arrays go, so they leave the method and are allocated on the heap.
    internal static object? Kept { get; private set; }

    private static long SizeOfArray(int length)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        Kept = new byte[length];
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [Fact]
    public void Attempts_a_full_collection_ran_during_are_passed_over_for_those_without_one()
    {
        var size = SizeOfArray(1000);
        var made = 0;
        // The first four attempts, all those asked for, each run a full collection and count more.
        var allocated = Allocations.Measure(() =>
        {
            Kept = new byte[1000];
            if (made++ >= 4) return;
            Kept = new byte[8000];
            GC.Collect();
        });
        Assert.Equal(size, allocated);
        Assert.True(made >= 8, $"{made} attempts");
    }

    [Fact]
    public void With_a_full_collection_in_every_attempt_the_fewest_of_all_is_given()
    {
        var size = SizeOfArray(1000);
        var made = 0;
        var allocated = Allocations.Measure(() =>
        {
            Kept = made++ == 2 ? new byte[1000] : new byte[3000];
            GC.Collect();
        });
        Assert.Equal(size, allocated);
        Assert.Equal(4 + Allocations.ExtraAttempts, made);
    }

    [Fact]
    public void An_attempt_that_counted_nothing_allocated_nothing_whatever_ran_during_it()
    {
        var made = 0;
        Assert.Equal(0, Allocations.Measure(() =>
        {
            made++;
            GC.Collect();
        }));
        Assert.Equal(1, made);
    }
}
