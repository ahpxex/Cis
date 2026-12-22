using System.Diagnostics;
using Cis.Graphics;
using Cis.Platform;
using Cis.UI;

namespace Cis.Gallery;

/// <summary>
/// The <c>--soak</c> run: the same cycle of <see cref="CycleFrames"/> frames, over and over, through everything the
/// gallery changes, then a check that memory stayed bounded. Each cycle shows every page in turn, in the sidebar's
/// order, each made anew and disposed when the next shows: the others for <see cref="BriefFrames"/> frames, and those
/// that change something for <see cref="PageFrames"/>: setting the level the slider page's slider and progress bar
/// are bound to while it shows, setting the name the text box page's box is bound to a dozen names in several scripts
/// while it shows, checking the drawing page's shapes moved, and changing the changing list's page's list item by item
/// while it shows (inserting, removing, moving, renaming, and trimming one end as it adds at the other in one batch),
/// checking after each change that its chips and rows show it, and putting it back as it started as the page ends.
/// Then the list of ten thousand items, which it scrolls to its end and back (handing every row other items). All
/// along, it resizes the window through four sizes twice, switches the theme sixteen times, and four times opens a
/// second gallery window on the animated drawing page and closes it, which starts and stops a render thread and
/// renderer each time.
/// </summary>
/// <remarks>
/// <para>
/// At the end of each cycle, when the run is in the same state as at the end of the one before (same size and theme,
/// the list's page shown with the list at the top, the second window closed), it waits for the render thread to draw
/// the frames before, collects garbage and samples the managed heap, the process's resident memory and threads, the
/// GPU memory of the device the window renders with, and what the window's renderer's caches hold
/// (<see cref="ViewStatistics.Caches"/>). Those caches grow until they are full, in steps that come when they come: a
/// page of the mask atlas is a megabyte of the heap and another of the device, taken at once when a frame needs room
/// the pages before it don't have, which may be in any cycle. So the run measures the heap and the GPU memory without
/// what the caches hold, and checks each cache within its own limits instead. The first quarter of the cycles warms up
/// (buffers growing to their size) and is not checked; the rest are split into an early and a late half, and the run
/// fails with exit code 6 if a measure's median grew from the early half to the late one by more than its tolerance,
/// or a cache held more than its limits in any sample. A leak grows every sample, so the medians move by about half
/// the checked cycles times what leaks each cycle, while noise in single samples doesn't move them. Every page is made
/// anew each cycle and disposed when the next shows, so what a page leaks shows up the same way.
/// </para>
/// <para>
/// The cycles are counted in frames, not time: a hidden window produces none, so a run covered for a while still ends
/// with all its cycles (and fails with 4 if hidden for long, as every run). Exit code 5: the list made no rows, or more
/// than fit in the window. Exit code 7: a second window closed without having shown a frame, so it exercised nothing
/// of rendering. Exit code 8: a page didn't do its part (the slider or the progress bar didn't show a level set, the
/// name box didn't show a name set, the drawing didn't move, or the changing list's chips or rows didn't show a change),
/// so the run covered less than it says. The run's windows stay above other apps'
/// (<see cref="Window.IsTopmost"/>), so a machine in use doesn't hide them.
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

    /// <summary>The frames each page that changes something (<see cref="Changes"/>) is shown for.</summary>
    public const int PageFrames = 100;

    /// <summary>The frames each other page but the list's is shown for: long enough to be laid out, drawn and settle.</summary>
    public const int BriefFrames = 12;

    /// <summary>The frames between names set while the text box page shows.</summary>
    private const int NameEvery = 8;

    /// <summary>The frames between levels set while the slider page shows.</summary>
    private const int LevelEvery = 10;

    /// <summary>The frames between changes to the changing list while its page shows.</summary>
    private const int TaskEvery = 6;

    /// <summary>
    /// The pages of a cycle in turn, from its first frame: each with the frame it first shows in and how many it shows
    /// for; the list's page last, to the cycle's end.
    /// </summary>
    private static readonly (GalleryPage Page, int Start, int Frames)[] s_schedule = Schedule();

    /// <summary>The first frame of the list's page in the cycle; the list scrolls down from the frame after it.</summary>
    private static readonly int s_listStarts = s_schedule[^1].Start;

    /// <summary>The last frame the list scrolls down in; from the next it scrolls back up, to the top at the cycle's end.</summary>
    private static readonly int s_listTurns = s_listStarts + ((CycleFrames - s_listStarts) / 2);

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

    /// <summary>
    /// Levels for the slider page, in and out of the slider's range and between its steps of 1: the slider takes the
    /// nearest level it can and sets the state to it, which the progress bar then follows.
    /// </summary>
    private static readonly double[] s_levels = [0, 100, 37, 62.4, -5, 140, 99.6, 50];

    /// <summary>How long a sample waits for the render thread to draw the frames produced before it.</summary>
    private static readonly TimeSpan s_renderWait = TimeSpan.FromSeconds(2);

    private static readonly Measure[] s_measures =
    [
        // The heap right after a full collection, but for the pages and masks the renderer's caches hold: exact but for
        // the runtime's own bookkeeping. Measured on an M5 Pro with Metal over five runs of three cycles: the mask
        // atlas took its pages in the second or third cycle, so the whole heap's medians grew by 0.92 to 0.94 MB in
        // three of them and fell by 0.07 MB in two, while without the caches they fell by 0.06 to 0.08 MB in all.
        new("managed heap outside the renderer's caches", s => s.Managed - s.Caches.Managed, Megabytes, 1 << 20),
        // The process's pages in memory, from every allocator (native included), the GC's regions, which it keeps or
        // gives back as it sees fit, and what the system maps into the process for its windows. Measured over twenty
        // cycles: steps of 2 to 8 MB between samples, while the managed heap and GPU memory stayed flat.
        new("resident memory", s => s.Resident, Megabytes, 32 << 20),
        // Textures, buffers and pipelines on the device, shared with every view on it (the second window's are gone),
        // but for the textures mirroring the atlases' pages and those the renderer's other caches hold. A layer page the
        // size of the window is kept while the last 120 frames used it, which depends on where the animation's time put
        // the sample: one or two such pages come and go (measured: 7 MB, either way). Layer pages have no limit of their
        // own, only their idle frames, so they stay in this measure, where one that leaked would show.
        new("GPU memory outside the renderer's caches", s => s.Gpu - s.Caches.Gpu, Megabytes, 16 << 20),
        // The thread pool starts and retires threads of its own; a leaked render thread is one more per window opened.
        new("threads", s => s.Threads, n => $"{n}", 4),
    ];

    /// <summary>The renderer's caches, each checked within its limits.</summary>
    private static readonly (string Name, Func<RendererCaches, CacheMemory> Read)[] s_caches =
    [
        ("mask atlas", c => c.Masks),
        ("color glyph atlas", c => c.ColorGlyphs),
        ("large path masks", c => c.LargeMasks),
        ("shadow masks", c => c.Shadows),
        ("bitmap textures", c => c.Bitmaps),
        ("video textures", c => c.Video),
    ];

    private readonly List<Sample> _samples = new();
    private readonly long _start = Stopwatch.GetTimestamp();
    private long _cycleStart = Stopwatch.GetTimestamp();
    private Window? _second;
    private int _secondWindows;
    private int _unseenSecondWindows;
    private int _maxRows;
    private int _namesSet;
    private int _namesShown;
    private int _levelsSet;
    private int _levelsShown;
    private int _drawingsMoved;
    private int _taskChanges;
    private int _taskChangesShown;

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

    protected override void Drive(Window window, int frame)
    {
        if (frame > FrameCount) return;
        var phase = frame % CycleFrames;
        var state = State;

        // The pages in turn, then the list's to the cycle's end.
        var slot = SlotAt(phase);
        var page = slot.Page;
        // A page's frames counted from 0, the frame it first shows in: a value set in one of them is checked in the
        // next, so that a value set late in the page is still checked on it.
        var pageFrame = phase - slot.Start;
        if (page == GalleryPage.Slider && Checks(pageFrame, LevelEvery))
        {
            // The level set in the frame before went through the slider, which set the state to a level it can take,
            // and was laid out and drawn since: the slider and the bar show it.
            if (ElementSearch.TryFindLabeled(window, SliderPage.LevelName) is Slider slider &&
                ElementSearch.TryFindLabeled(window, SliderPage.LevelReachedName) is ProgressBar bar &&
                slider.Value == state.Level.Value && double.IsInteger(slider.Value) && slider.Value is >= 0 and <= 100 &&
                bar.Value == state.Level.Value / 100)
            {
                _levelsShown++;
            }
        }
        if (page == GalleryPage.Slider && Sets(pageFrame, LevelEvery))
        {
            state.Level.Value = s_levels[_levelsSet++ % s_levels.Length];
        }
        if (page == GalleryPage.TextBox && Checks(pageFrame, NameEvery))
        {
            // The name set in the frame before was laid out and drawn since: the box shows it.
            if (ElementSearch.TryFindLabeled(window, TextBoxPage.NameBox) is TextBox { Text: var text } && text == state.Name.Value) _namesShown++;
        }
        if (page == GalleryPage.TextBox && Sets(pageFrame, NameEvery))
        {
            state.Name.Value = s_names[_namesSet++ % s_names.Length];
        }
        // The drawing page's last frame: its clock has counted the frames since the page showed.
        if (page == GalleryPage.Drawing && pageFrame == slot.Frames - 1 && ElementSearch.TryFind<Clock>(window) is { Time.Value: > 0 })
        {
            _drawingsMoved++;
        }
        state.Page.Value = page;

        // The changing list: each change checked in the frame after it, once laid out and drawn, and the list put back
        // as it started in the page's last frame, so the cycle ends in the state it began in.
        if (page == GalleryPage.Changes && Checks(pageFrame, TaskEvery) && TasksShown(window, state.Tasks)) _taskChangesShown++;
        if (page == GalleryPage.Changes && Sets(pageFrame, TaskEvery)) ChangeTasks(state.Tasks);
        if (page == GalleryPage.Changes && pageFrame == PageFrames - 1) state.Tasks.Restore();

        // Down the whole list in the first half of its page's frames and back up in the second, to the top at the end.
        if (ShownList(window) is { } list)
        {
            var step = ListPage.ItemCount * list.RowHeight / (s_listTurns - s_listStarts - 20);
            list.ScrollBy(0, phase > s_listStarts && phase <= s_listTurns ? step : -step);
            _maxRows = Math.Max(_maxRows, list.RowCount);
        }

        // Resizing renders a frame of the new size right away: done after this frame, not inside it.
        if (phase % ResizeEvery == 0)
        {
            var size = s_sizes[phase / ResizeEvery % s_sizes.Length];
            window.Dispatcher.Post(() => window.View?.TryResize(size));
        }
        if (phase % ThemeEvery == 0) state.Dark.Value = !state.Dark.Value;
        if (phase % SecondWindowEvery == SecondWindowOpens) OpenSecondWindow();
        if (phase % SecondWindowEvery == SecondWindowCloses) CloseSecondWindow(countUnseen: true);

        if (phase == 0) TakeSample(window);
    }

    /// <summary>
    /// Changes the changing list once, in a sequence that goes through every kind of change, keeping it between 4 and
    /// 20 items so its chips stay a few lines and its rows a few screens.
    /// </summary>
    private void ChangeTasks(ChangingList tasks)
    {
        var items = tasks.Items;
        var count = items.Peek().Count;
        var n = _taskChanges++;
        switch (n % 5)
        {
            case 0 when count < 20:
                tasks.Add(n % (count + 1));
                break;
            case 1 when count > 4:
                items.RemoveAt(n % count);
                break;
            case 2 when count > 1:
                items.Move(n % count, n / 5 % count);
                break;
            case 3 when count > 0:
                tasks.Rename(n % count);
                break;
            default:
                // As a log trims its oldest line as it adds one: both in one batch.
                Cis.Reactive.Reactive.Batch(() =>
                {
                    tasks.Add(items.Peek().Count);
                    if (items.Peek().Count > 4) items.RemoveAt(0);
                });
                break;
        }
    }

    /// <summary>Whether the changing list's chips show every item in order, and its rows those at its top.</summary>
    private static bool TasksShown(Window window, ChangingList tasks)
    {
        var items = tasks.Items.Peek();
        if (ElementSearch.TryFindLabeled(window, ChangesPage.Chips) is not { } chips) return false;
        if (chips.ChildCount != items.Count) return false;
        for (var i = 0; i < items.Count; i++)
        {
            if (chips.GetChild(i) is not Label { Text: var text } || text != items[i]) return false;
        }
        if (ElementSearch.TryFind<VirtualList<string>>(window) is not { } list || list.Offset.Y != 0) return false;
        var rows = new List<Label>();
        VisibleLabels(list, rows);
        rows.Sort((a, b) => a.BoundsInWindow.Y.CompareTo(b.BoundsInWindow.Y));
        var shown = Math.Min(items.Count, (int)MathF.Ceiling(list.ViewportSize.Height / ChangesPage.RowHeight));
        if (rows.Count != shown) return false;
        for (var i = 0; i < shown; i++)
        {
            if (rows[i].Text != items[i]) return false;
        }
        return true;
    }

    private static void VisibleLabels(Element element, List<Label> labels)
    {
        for (var i = 0; i < element.ChildCount; i++)
        {
            var child = element.GetChild(i);
            if (!child.IsVisible) continue;
            if (child is Label label) labels.Add(label);
            else VisibleLabels(child, labels);
        }
    }

    /// <summary>Whether <paramref name="page"/> changes something while it shows, and so shows for <see cref="PageFrames"/> frames.</summary>
    private static bool Changes(GalleryPage page) =>
        page is GalleryPage.Slider or GalleryPage.TextBox or GalleryPage.Drawing or GalleryPage.Changes;

    private static (GalleryPage Page, int Start, int Frames)[] Schedule()
    {
        var slots = new List<(GalleryPage, int, int)>();
        var start = 1;
        foreach (var info in Catalog.Pages)
        {
            if (info.Page == GalleryPage.List) continue;
            var frames = Changes(info.Page) ? PageFrames : BriefFrames;
            slots.Add((info.Page, start, frames));
            start += frames;
        }
        // The list scrolls to its end and back in what is left, which must be enough to hand every row other items.
        if (CycleFrames - start < 1000) throw new InvalidOperationException($"The pages take {start} of a cycle's {CycleFrames} frames, leaving the list too few.");
        slots.Add((GalleryPage.List, start, CycleFrames - start));
        return slots.ToArray();
    }

    /// <summary>The page shown at frame <paramref name="phase"/> of a cycle: the list's at 0, the last frame of the cycle before.</summary>
    private static (GalleryPage Page, int Start, int Frames) SlotAt(int phase)
    {
        if (phase == 0) return s_schedule[^1];
        foreach (var slot in s_schedule)
        {
            if (phase < slot.Start + slot.Frames) return slot;
        }
        return s_schedule[^1];
    }

    /// <summary>Whether a page sets a value in its frame <paramref name="pageFrame"/>, one every <paramref name="every"/> frames but in its last.</summary>
    private static bool Sets(int pageFrame, int every) => pageFrame % every == every - 1 && pageFrame < PageFrames - 1;

    /// <summary>Whether a page checks, in its frame <paramref name="pageFrame"/>, the value it set in the frame before.</summary>
    private static bool Checks(int pageFrame, int every) => pageFrame % every == 0 && pageFrame > 0;

    /// <summary>
    /// A second gallery window, animating, as an app opening a window for a while and closing it: with its own state,
    /// which goes with the bindings and elements built for it when it closes. It is smaller than the gallery's window in
    /// every size of the run, so it never covers it whole: a covered window produces no frames, and the run counts the
    /// gallery window's.
    /// </summary>
    private void OpenSecondWindow()
    {
        if (App is not { } app) return;
        var window = GalleryWindow.Create(new GalleryState(GalleryPage.Drawing), title: "Cis Gallery (soak)", size: new Size(400, 300), topmost: true);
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
        var view = window.View;
        // The render thread may still be drawing the frame before this one, and a frame can add a page to an atlas,
        // which its caches report only once drawn: the heap would hold the page before the report counts it.
        if (view is not null && !RendererCaughtUp(view))
        {
            PrintError($"the render thread didn't draw the frames before cycle {_samples.Count + 1}'s sample within " +
                $"{s_renderWait.TotalSeconds:F0} s; the caches it reports may lag.");
        }
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        var managed = GC.GetTotalMemory(false);
        var stats = view?.Statistics ?? default;
        using var process = Process.GetCurrentProcess();
        var sample = new Sample(managed, process.WorkingSet64, stats.GpuMemory, process.Threads.Count, stats.Caches);
        _samples.Add(sample);
        var seconds = Stopwatch.GetElapsedTime(_cycleStart).TotalSeconds;
        _cycleStart = Stopwatch.GetTimestamp();
        Print($"cycle {_samples.Count}/{Cycles} in {seconds:F0} s: " + string.Join(", ", s_measures.Select(m => $"{m.Name} {m.Format(m.Read(sample))}")) +
            $"; the caches hold {Megabytes(sample.Caches.Managed)} of the heap's {Megabytes(sample.Managed)} and " +
            $"{Megabytes(sample.Caches.Gpu)} of the GPU's {Megabytes(sample.Gpu)}");
    }

    /// <summary>
    /// Waits, up to <see cref="s_renderWait"/>, until the render thread has drawn every frame produced before the one
    /// being produced now, which it does without this thread; a backend that draws on this thread has already. The
    /// render thread then draws nothing until this frame is submitted, after the sample.
    /// </summary>
    private static bool RendererCaughtUp(IPlatformView view)
    {
        var start = Stopwatch.GetTimestamp();
        while (true)
        {
            // The frame being produced counts in Produced already where a render thread draws the frames, and not yet
            // where they are drawn as they are produced.
            var stats = view.Statistics;
            if (stats.Presented + stats.Skipped >= stats.Produced - 1) return true;
            if (Stopwatch.GetElapsedTime(start) > s_renderWait) return false;
            Thread.Sleep(1);
        }
    }

    protected override int Check(Window window, ViewStatistics stats)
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
        Print($"{_levelsShown} of {_levelsSet} levels shown; {_namesShown} of {_namesSet} names shown; " +
            $"the drawing moved in {_drawingsMoved} of {Cycles} cycles; {_taskChangesShown} of {_taskChanges} changes to the changing list shown");
        if (_levelsSet == 0 || _levelsShown < _levelsSet || _namesSet == 0 || _namesShown < _namesSet || _drawingsMoved < Cycles ||
            _taskChanges == 0 || _taskChangesShown < _taskChanges)
        {
            PrintError("a page didn't do its part.");
            exitCode = 8;
        }
        foreach (var measure in s_measures)
        {
            var (early, late) = Halves(measure);
            var verdict = late - early > measure.Tolerance ? "GREW" : "bounded";
            Print($"{measure.Name}: median {measure.Format(early)} early, {measure.Format(late)} late " +
                $"(tolerance {measure.Format(measure.Tolerance)}): {verdict}");
            if (late - early > measure.Tolerance) exitCode = 6;
        }
        foreach (var cache in s_caches)
        {
            // Its most in any sample (warm-up included: a cache is never over its limits), against its limits.
            var held = _samples.Select(s => cache.Read(s.Caches)).ToArray();
            var limits = held.Length > 0 ? held[^1] : default;
            var (managed, gpu) = held.Length > 0 ? (held.Max(c => c.Managed), held.Max(c => c.Gpu)) : (0, 0);
            var over = Array.FindIndex(held, c => !c.IsWithinLimits);
            Print($"{cache.Name}: at most {Megabytes(managed)} of the heap (limit {Megabytes(limits.ManagedLimit)}) and " +
                $"{Megabytes(gpu)} on the GPU (limit {Megabytes(limits.GpuLimit)}): " + (over < 0 ? "within its limits" : "OVER THEM"));
            if (over < 0) continue;
            PrintError($"in cycle {over + 1} the {cache.Name} held {Megabytes(held[over].Managed)} of the heap and {Megabytes(held[over].Gpu)} on the GPU, over its limits.");
            exitCode = 6;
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
    /// <param name="Caches">What the window's renderer's caches held, part of <paramref name="Managed"/> and <paramref name="Gpu"/>.</param>
    public readonly record struct Sample(long Managed, long Resident, long Gpu, long Threads, RendererCaches Caches);

    /// <summary>A measure the run checks, and how much its median may grow from the early cycles to the late ones.</summary>
    private sealed record Measure(string Name, Func<Sample, long> Read, Func<long, string> Format, long Tolerance);
}
