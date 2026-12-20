using System.Globalization;
using System.Runtime.InteropServices;
using Cis.Graphics;
using Cis.Graphics.Rasterization;
using static Cis.Testing.TestScenes;

namespace Cis.Rendering.OpenGL.Tests;

/// <summary>Tests that read the whole process's memory, and so must not run alongside others.</summary>
[CollectionDefinition(nameof(WholeProcess), DisableParallelization = true)]
public sealed class WholeProcess;

/// <summary>What windows coming and going cost the process's memory over time.</summary>
[Collection(nameof(WholeProcess))]
public sealed partial class MemoryTests
{
    /// <summary>
    /// An app's main window stays open while others open and close, each on a render thread of its own, as the
    /// Gallery's soak does: the process's resident memory stays where it was once the first few have come and gone.
    /// Each renderer making a context of its own and destroying it grew it without bound, though nothing leaked
    /// (glibc keeps what the driver frees on those threads, see <see cref="GLContext"/>): by tens of megabytes over
    /// these windows.
    /// </summary>
    [Fact]
    public void Windows_opening_and_closing_on_threads_of_their_own_keep_resident_memory_bounded()
    {
        const int WarmUp = 3, Windows = 80;
        const long Tolerance = 12 << 20;
        using var connection = new WaylandTestConnection(Gpu.RequireCompositor());
        using var main = GLRenderer.TryCreate(new WaylandTestPresenter(connection), new MaskAtlas())
            ?? throw new InvalidOperationException("EGL made no OpenGL 4.5 core context this time.");
        Assert.Equal(RenderResult.Presented, main.Render(Frame(0), new Size(64, 48), 1, null));
        long settled = 0;
        for (var i = 0; i < WarmUp + Windows; i++)
        {
            if (i == WarmUp) settled = Resident();
            var n = i;
            Exception? failure = null;
            // A window's render thread, new with each window.
            var thread = new Thread(() =>
            {
                try
                {
                    using var renderer = GLRenderer.TryCreate(new WaylandTestPresenter(connection), new MaskAtlas())
                        ?? throw new InvalidOperationException("EGL made no OpenGL 4.5 core context this time.");
                    for (var f = 0; f < 3; f++) Assert.Equal(RenderResult.Presented, renderer.Render(Frame(n + f), new Size(64 + (n % 3), 48), 1, null));
                }
                catch (Exception e)
                {
                    failure = e;
                }
            });
            thread.Start();
            thread.Join();
            if (failure is not null) throw new AggregateException(failure);
            connection.Roundtrip();
        }
        var final = Resident();
        TestContext.Current.TestOutputHelper?.WriteLine($"Resident memory after {WarmUp} windows {settled >> 10} kB, after {Windows} more {final >> 10} kB; {Malloc()}.");
        Assert.True(final - settled < Tolerance,
            $"Resident memory grew by {(final - settled) / (1024.0 * 1024):F1} MB over {Windows} windows opened and closed after the first {WarmUp} (at most {Tolerance >> 20} MB): {settled >> 10} kB to {final >> 10} kB; {Malloc()}.");
    }

    private static Scene Frame(int i) => Record(ctx =>
    {
        ctx.FillRectangle(new Rect(i % 40, 8, 16, 16), Colors.Red);
        ctx.FillRectangle(new Rect(4, 4 + (i % 20), 24, 8), Color.FromRgba(0, 0, 255, 128), 3);
    }, Colors.White);

    /// <summary>
    /// The process's resident memory (<c>VmRSS</c>), in bytes, after a garbage collection that gives back what the
    /// managed heap doesn't use: its committed space grows with the frames' garbage, which isn't what this measures.
    /// </summary>
    private static long Resident()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        var line = File.ReadLines("/proc/self/status").First(l => l.StartsWith("VmRSS:", StringComparison.Ordinal));
        return long.Parse(line["VmRSS:".Length..].Trim().Split(' ')[0], CultureInfo.InvariantCulture) * 1024;
    }

    /// <summary>What glibc's allocator holds, for the message: in use, and freed but kept in its arenas.</summary>
    private static string Malloc()
    {
        try
        {
            var info = mallinfo2();
            return $"malloc has {info.InUse >> 10} kB in use and keeps {info.Free >> 10} kB freed";
        }
        catch (EntryPointNotFoundException)
        {
            return "the C library has no mallinfo2";
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MallInfo2
    {
        public nuint Arena, Ordblks, Smblks, Hblks, Hblkhd, Usmblks, Fsmblks, InUse, Free, Keepcost;
    }

    [LibraryImport("libc")]
    private static partial MallInfo2 mallinfo2();
}
