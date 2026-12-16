using System.Diagnostics;

namespace Cis.Rendering.Gpu.Testing;

/// <summary>
/// Readings of the device memory a backend reports (<see cref="IGpuBackend.AllocatedBytes"/>), which on some devices
/// (Metal's) goes down a little after the GPU has finished with what was released.
/// </summary>
internal static class GpuMemory
{
    /// <summary>How long the count must stay unchanged to count as settled: far longer than the delays measured.</summary>
    private static readonly TimeSpan s_quiet = TimeSpan.FromMilliseconds(100);

    /// <summary>How long a reading may take to settle before the test fails: far longer still.</summary>
    private static readonly TimeSpan s_deadline = TimeSpan.FromSeconds(5);

    public static long Allocated(GpuTestRenderer renderer) => renderer.Backend.AllocatedBytes;

    /// <summary>
    /// Reads the count until it has not changed for <see cref="s_quiet"/>, so that releases still pending have landed.
    /// </summary>
    public static long Settled(GpuTestRenderer renderer)
    {
        var clock = Stopwatch.StartNew();
        var value = Allocated(renderer);
        var since = clock.Elapsed;
        while (clock.Elapsed - since < s_quiet)
        {
            Assert.True(clock.Elapsed < s_deadline, $"GPU memory kept changing for {s_deadline.TotalSeconds} s.");
            Thread.Sleep(1);
            var next = Allocated(renderer);
            if (next == value) continue;
            value = next;
            since = clock.Elapsed;
        }
        return value;
    }

    /// <summary>
    /// Reads the count until it equals <paramref name="expected"/> or <see cref="s_deadline"/> passes, and returns the
    /// last reading, for the caller to compare with <paramref name="expected"/>.
    /// </summary>
    public static long WaitFor(GpuTestRenderer renderer, long expected)
    {
        var clock = Stopwatch.StartNew();
        var value = Allocated(renderer);
        while (value != expected && clock.Elapsed < s_deadline)
        {
            Thread.Sleep(1);
            value = Allocated(renderer);
        }
        return value;
    }
}
