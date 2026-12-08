using System.Diagnostics;
using Cis.Platform;
using Cis.Threading;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// The <c>--soak</c> run: the same cycle of <see cref="CycleFrames"/> frames, over and over, through everything the
/// gallery changes, then a check that memory stayed bounded. Each cycle scrolls the list of ten thousand items to its
/// end and back (handing every row other items), resizes the window through four sizes twice, switches the theme
/// sixteen times, sets the text the name box is bound to a dozen names in several scripts, and four times opens a
/// second gallery window and closes it, which starts and stops a render thread and renderer each time.
/// </summary>
/// <remarks>
/// <para>
/// At the end of each cycle, when the run is in the same state as at the end of the one before (same size and theme,
/// list at the top, the second window closed), it collects garbage and samples the managed heap, the process's resident
/// memory and threads, and the GPU memory of the device the window renders with. What only caches hold can grow until
/// they are full, so the first quarter of the cycles warms up and is not checked; the rest are split into an early
/// and a late half, and the run fails with exit code 6 if a measure's median grew from the early half to the late one
/// by more than its tolerance. A leak grows every sample, so the medians move by about half the checked cycles times
/// what leaks each cycle, while noise in single samples doesn't move them.
/// </para>
/// <para>
/// The cycles are counted in frames, not time: a hidden window produces none, so a run covered for a while still ends
/// with all its cycles (and fails with 4 if hidden for long, as every run). Exit code 5: the list made no rows, or more
/// than fit in the window. Exit code 7: a second window closed without having shown a frame, so it exercised nothing
/// of rendering. The run's windows stay above other apps' (<see cref="Window.IsTopmost"/>), so a machine in use
/// doesn't hide them.
/// </para>
/// </remarks>
public sealed class SoakTest : GalleryRun
{
    /// <summary>The frames of one cycle.</summary>
    public const int CycleFrames = 2400;

    /// <summary>The cycles a run takes unless told otherwise.</summary>
    public const int DefaultCycles = 20;

    /// <summary>The fewest cycles that leave an early and a late half to compare after warming up.</summary>
    public const int MinCycles = 3;

    private const int ResizeEvery = 300;
    private const int ThemeEvery = 150;
    private const int NameEvery = 40;

    /// <summary>The second window opens at this frame of every <see cref="SecondWindowEvery"/>, and closes at the next.</summary>
    private const int SecondWindowOpens = 100;
    private const int SecondWindowCloses = 400;
    private const int SecondWindowEvery = 600;

    /// <summary>More rows than a list in the largest window of the run shows (with spares), however long the list.</summary>
    private const int MaxRows = 60;

    /// <summary>The window's sizes, starting from the one it opens with.</summary>
    private static readonly Size[] s_sizes = [new(1000, 680), new(640, 480), new(1280, 820), new(820, 560)];

    private static readonly string[] s_names =
    [
        "Ada", "Grace Hopper", "李白", "محمد بن موسى", "😀👍🏽 emoji", "Zoë", "",
        "a name long enough that the greeting under it breaks onto a second line in the narrower window sizes",
        "Ωμέγα", "日本語の名前", "עברית 123", "x",
    ];

    private static readonly Measure[] s_measures =
    [
        // The heap right after a full collection: exact but for the runtime's own bookkeeping.
        new("managed heap", s => s.Managed, Megabytes, 1 << 20),
        // The process's pages in memory, from every allocator (native included), the GC's regions, which it keeps or
        // gives back as it sees fit, and what the system maps into the process for its windows. Measured over twenty
        // cycles: steps of 2 to 8 MB between samples, while the managed heap and GPU memory stayed flat.
        new("resident memory", s => s.Resident, Megabytes, 32 << 20),
        // Textures, buffers and pipelines on the device, shared with every view on it (the second window's are gone).
        // A layer page the size of the window is kept while the last 120 frames used it, which depends on where the
        // animation's time put the sample: one or two such pages come and go (measured: 7 MB, either way).
        new("GPU memory", s => s.Gpu, Megabytes, 16 << 20),
        // The thread pool starts and retires threads of its own; a leaked render thread is one more per window opened.
        new("threads", s => s.Threads, n => $"{n}", 4),
    ];

    private readonly List<Sample> _samples = new();
    private readonly long _start = Stopwatch.GetTimestamp();
    private long _cycleStart = Stopwatch.GetTimestamp();
    private Window? _second;
    private int _secondWindows;
    private int _unseenSecondWindows;
    private int _maxRows;

    /// <param name="cycles">The cycles to run, at least <see cref="MinCycles"/>.</param>
    /// <param name="requireMetal">Whether rendering with anything but Metal fails the run (exit code 2).</param>
    public SoakTest(int cycles, bool requireMetal)
        : base("soak", FramesOf(cycles), requireMetal)
    {
        Cycles = cycles;
    }

    private static int FramesOf(int cycles)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(cycles, MinCycles);
        return checked(cycles * CycleFrames);
    }

    public int Cycles { get; }

    /// <summary>The samples taken so far, one per cycle.</summary>
    public IReadOnlyList<Sample> Samples => _samples;

    protected override void Drive(Window window, GalleryPage page, int frame)
    {
        if (frame > FrameCount) return;
        var phase = frame % CycleFrames;

        // Down the whole list in the first half of the cycle and back up in the second, eight rows or so a frame.
        var step = GalleryPage.ItemCount * page.List.RowHeight / (CycleFrames / 2);
        page.List.ScrollBy(0, phase is > 0 and <= CycleFrames / 2 ? step : -step);
        _maxRows = Math.Max(_maxRows, page.List.RowCount);

        // Resizing renders a frame of the new size right away: done after this frame, not inside it.
        if (phase % ResizeEvery == 0)
        {
            var size = s_sizes[phase / ResizeEvery % s_sizes.Length];
            Dispatcher.UIThread.Post(() => window.View?.TryResize(size));
        }
        if (phase % ThemeEvery == 0) window.Theme = window.Theme == Theme.Dark ? Theme.Light : Theme.Dark;
        if (phase % NameEvery == 0) page.Name.Value = s_names[phase / NameEvery % s_names.Length];
        if (phase % SecondWindowEvery == SecondWindowOpens) OpenSecondWindow();
        if (phase % SecondWindowEvery == SecondWindowCloses) CloseSecondWindow(countUnseen: true);

        if (phase == 0) TakeSample(window);
    }

    /// <summary>
    /// A second gallery window, animating, as an app opening a window for a while and closing it. It is smaller than
    /// the gallery's window in every size of the run, so it never covers it whole: a covered window produces no frames,
    /// and the run counts the gallery window's.
    /// </summary>
    private void OpenSecondWindow()
    {
        if (App is not { } app) return;
        var window = new Window { Title = "Cis Gallery (soak)", InitialSize = new Size(400, 300), IsTopmost = true };
        var page = new GalleryPage(window);
        window.Content = page.Root;
        window.Rendering += timing =>
        {
            if (page.Advance(timing.TargetTime)) window.RequestFrame();
        };
        window.Open(app);
        _second = window;
        _secondWindows++;
    }

    /// <param name="countUnseen">Whether a window that never showed a frame counts against the run (it had its time open).</param>
    private void CloseSecondWindow(bool countUnseen)
    {
        if (_second is null) return;
        if (countUnseen && _second.View is { Statistics.Presented: 0 }) _unseenSecondWindows++;
        _second.Close();
        _second = null;
    }

    private void TakeSample(Window window)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        using var process = Process.GetCurrentProcess();
        var sample = new Sample(GC.GetTotalMemory(false), process.WorkingSet64, window.View?.Statistics.GpuMemory ?? 0, process.Threads.Count);
        _samples.Add(sample);
        var seconds = Stopwatch.GetElapsedTime(_cycleStart).TotalSeconds;
        _cycleStart = Stopwatch.GetTimestamp();
        Print($"cycle {_samples.Count}/{Cycles} in {seconds:F0} s: " + string.Join(", ", s_measures.Select(m => $"{m.Name} {m.Format(m.Read(sample))}")));
    }

    protected override int Check(Window window, GalleryPage page, ViewStatistics stats)
    {
        CloseSecondWindow(countUnseen: false);
        Print($"{Cycles} cycles in {Stopwatch.GetElapsedTime(_start).TotalMinutes:F1} min; {_secondWindows} second windows opened and closed " +
            $"({_unseenSecondWindows} never showed a frame); at most {_maxRows} rows made");
        var exitCode = 0;
        if (_maxRows is 0 or > MaxRows)
        {
            PrintError($"the list made {_maxRows} rows at most.");
            exitCode = 5;
        }
        if (_unseenSecondWindows > 0)
        {
            PrintError($"{_unseenSecondWindows} second windows closed without showing a frame.");
            exitCode = 7;
        }
        foreach (var measure in s_measures)
        {
            var (early, late) = Halves(measure);
            var verdict = late - early > measure.Tolerance ? "GREW" : "bounded";
            Print($"{measure.Name}: median {measure.Format(early)} early, {measure.Format(late)} late " +
                $"(tolerance {measure.Format(measure.Tolerance)}): {verdict}");
            if (late - early > measure.Tolerance) exitCode = 6;
        }
        return exitCode;
    }

    /// <summary>The medians of the early and the late half of the cycles after the warm-up.</summary>
    private (long Early, long Late) Halves(Measure measure)
    {
        var warmUp = Math.Max(1, _samples.Count / 4);
        var checkedSamples = _samples.Skip(warmUp).Select(measure.Read).ToArray();
        var half = checkedSamples.Length / 2;
        return (Median(checkedSamples[..half]), Median(checkedSamples[half..]));
    }

    private static long Median(long[] values)
    {
        Array.Sort(values);
        var middle = values.Length / 2;
        return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
    }

    private static string Megabytes(long bytes) => $"{bytes / 1048576.0:F2} MB";

    /// <summary>What the run measures at the end of a cycle.</summary>
    /// <param name="Managed">Bytes in the managed heap after a full collection.</param>
    /// <param name="Resident">Bytes of the process in physical memory.</param>
    /// <param name="Gpu">Bytes allocated on the window's GPU device; 0 for the CPU renderer.</param>
    /// <param name="Threads">The process's threads.</param>
    public readonly record struct Sample(long Managed, long Resident, long Gpu, long Threads);

    /// <summary>A measure the run checks, and how much its median may grow from the early cycles to the late ones.</summary>
    private sealed record Measure(string Name, Func<Sample, long> Read, Func<long, string> Format, long Tolerance);
}
