using System.Diagnostics;
using Cis.Books.Library;
using Cis.Platform;
using Cis.Testing;

namespace Cis.Books.Tests;

/// <summary>
/// Tests that time work or measure the process's memory, and so must not run alongside others: the collection keeps
/// this assembly's other tests off, and the <c>Category=Timed</c> trait lets a run keep other test assemblies off too
/// (CI times them in a step of their own, one assembly at a time).
/// </summary>
[CollectionDefinition(nameof(Timed), DisableParallelization = true)]
public sealed class Timed;

/// <summary>
/// What reading costs: the UI thread's time and allocations for a page turn, how soon a long part is ready to read,
/// and memory over a long read, page by page through a whole book again and again.
/// </summary>
[Collection(nameof(Timed))]
[Trait("Category", "Timed")]
public sealed class ReaderPerformanceTests(ITestOutputHelper output) : IDisposable
{
    /// <summary>How many times a drag is made to time it.</summary>
    private const int Drags = 5;

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("cis-books-performance-");

    private string Library => Path.Combine(_folder.FullName, "Library");

    private static readonly string[] s_sentences =
    [
        "It is a truth universally acknowledged, that a single man in possession of a good fortune, must be in want of a wife.",
        "However little known the feelings or views of such a man may be on his first entering a neighbourhood, this truth is so well fixed in the minds of the surrounding families, that he is considered the rightful property of some one or other of their daughters.",
        "“My dear Mr. Bennet,” said his lady to him one day, “have you heard that Netherfield Park is let at last?”",
        "Mr. Bennet replied that he had not.",
        "“But it is,” returned she; “for Mrs. Long has just been here, and she told me all about it.”",
    ];

    /// <summary>A book of <paramref name="parts"/> parts (“Part 1”…), each a heading and <paramref name="paragraphs"/> paragraphs of prose with some emphasis.</summary>
    private string MakeBook(int parts, int paragraphs)
    {
        var builder = new EpubBuilder { Title = "Long", Identifier = "long" };
        for (var part = 1; part <= parts; part++)
        {
            var text = string.Concat(Enumerable.Range(0, paragraphs).Select(i =>
                $"<p>{s_sentences[i % s_sentences.Length]} <em>{s_sentences[(i + 1) % s_sentences.Length]}</em> {s_sentences[(i + 3) % s_sentences.Length]}</p>"));
            builder.Chapter($"Part {part}", $"<h1>Part {part}</h1>{text}");
        }
        return builder.BuildFile(_folder.FullName, "long.epub");
    }

    /// <summary>The app on <paramref name="book"/>, open to its first page with the parts either side ready, frames unchecked (checking costs time and allocates).</summary>
    private BooksHarness Open(string book)
    {
        var ui = new BooksHarness(Library, [book], size: new Size(1000, 700), checkFrames: false);
        ui.WaitFor(ui.State.Opening);
        ui.WaitUntil(() => ui.State.Reading.Peek()?.Shown.Peek() is not null);
        ui.WaitFor(ui.State.Reading.Peek()!.MakingNeighbors);
        return ui;
    }

    /// <summary>Presses <paramref name="key"/>, then lets the page slide, frame by frame, until the window is still.</summary>
    private static void Turn(BooksHarness ui, Key key, Action? frameStarting = null)
    {
        ui.View.SendKey(new KeyEvent(KeyEventKind.Down, key, key, KeyModifiers.None, false, ui.Platform.Time));
        ui.View.SendKey(new KeyEvent(KeyEventKind.Up, key, key, KeyModifiers.None, false, ui.Platform.Time));
        while (true)
        {
            frameStarting?.Invoke();
            if (ui.Platform.RenderFrames() == 0) break;
            ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
        }
    }

    /// <summary>
    /// Turning a page, forward and back within a long part: the UI thread handles the key and fills each frame of the
    /// slide in a small part of a 120 Hz frame (8.3 ms), and allocates nothing: not for the footer's new words, nor for
    /// the timer that waits for the reader's place to settle.
    /// </summary>
    /// <remarks>
    /// The pages are laid out when the part is, so a turn records the page it brings and then only moves it: measured
    /// on an M5 Pro, the key takes some 3 µs and the slowest frame 40 µs of the UI thread. The budget of a quarter of a
    /// frame leaves room for much slower machines and for the frames rendered between (here by the CPU, on this thread,
    /// outside what is timed). The footer is written into its label's characters, and the timer that saves the place
    /// once it settles is started again rather than made anew, so twenty turns allocate nothing on the UI thread. The
    /// save itself, once the place has stayed put for a second (never between turns here), is a write on the library's
    /// worker: a task and its completion back on the UI thread, some 1.2 KB measured on an M5 Pro, once per settle.
    /// </remarks>
    [Fact]
    public void A_page_turn_costs_the_UI_thread_a_small_part_of_a_frame_and_allocates_nothing()
    {
        SkipUnlessOptimized();
        using var ui = Open(MakeBook(parts: 1, paragraphs: 300));
        Assert.StartsWith("Page 1 of 91", ui.Footer(), StringComparison.Ordinal);
        // Passages highlighted through the pages turned, as a reader's would be.
        var session = ui.State.Reading.Peek()!;
        for (var i = 0; i < 12; i++) ui.Do(() => session.AddHighlight(i * 1500, (i * 1500) + 300, (HighlightColor)(i % 5)));
        Assert.Equal(12, session.Highlights.Peek().Length);

        var started = 0L;
        var times = new List<double>();
        ui.View.FrameProduced += (_, _) => times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        void Turns(int count)
        {
            for (var i = 0; i < count; i++)
            {
                started = Stopwatch.GetTimestamp();
                Turn(ui, i < count / 2 ? Key.ArrowRight : Key.ArrowLeft, () => started = Stopwatch.GetTimestamp());
            }
        }

        // Every method a turn runs is called often enough for the JIT to optimize it, as in an app read for a while.
        for (var i = 0; i < 5; i++) Turns(20);
        times.Clear();
        var frames = ui.View.FrameCount;
        Turns(20);
        times.Sort();
        output.WriteLine($"{ui.View.FrameCount - frames} frames for 20 turns: the UI thread's part median {times[times.Count / 2]:F3} ms, slowest {times[^1]:F3} ms");
        Assert.True(ui.View.FrameCount - frames >= 40, "Each turn slides the page over several frames.");
        Assert.True(times[^1] < 2.08, $"The slowest frame of a turn took the UI thread {times[^1]:F2} ms, over a quarter of a 120 Hz frame.");

        Allocations.SkipUnlessOptimized();
        var bytes = Allocations.Measure(() => Turns(20));
        output.WriteLine($"Allocated over 20 turns: {bytes} bytes");
        Assert.Equal(0, bytes);

        // Once the place stays put it is saved, once per settle and not per turn: that write allocates.
        void TurnAndSave()
        {
            Turn(ui, Key.ArrowRight);
            ui.Platform.AdvanceTime(Reading.ReadingSession.SaveDelay);
            ui.WaitFor(session.LastSave);
        }
        TurnAndSave();
        var saving = Allocations.Measure(TurnAndSave);
        output.WriteLine($"A turn whose place is then saved allocated {saving} bytes");
        Assert.Equal(session.Position, ui.State.Reading.Peek()!.Book.Position.Peek());
        Assert.True(saving < 2048, $"Saving the place allocated {saving} bytes, more than the write and its completion take.");
    }

    /// <summary>
    /// Resizing the window as a drag does, a little each frame: each frame lays the whole part out again for the new
    /// width (the UI thread re-breaks its lines; its shaping is kept) within a 120 Hz frame, and the reader stays at the
    /// same place in the text.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The part is some 100 pages at the widest. On an M5 Pro each frame of the drag takes the UI thread about 2 ms
    /// (the slowest about 3); on CI's runner, some three times slower, about 6.5 ms.
    /// </para>
    /// <para>
    /// The drag is made <see cref="Drags"/> times, and each of its steps counts as its fastest: a step does the same work
    /// each time, so what one took longer once is the machine's, a shared one doing something else (over 22 of CI's
    /// runs, the frame nine in ten were within ranged from 3.6 to 11.8 ms on much the same code, a third of them over the
    /// budget), while a drag that got slower is slower every time. Of those, nine in ten are held to a 120 Hz frame.
    /// </para>
    /// <para>
    /// The drag is timed once the JIT has stopped compiling on the UI thread: a method with a long loop that is still
    /// unoptimized when a call loops long enough is compiled again, in the middle of that call (on-stack replacement),
    /// which took one frame some 7 ms (<c>Paginate</c>). That is the JIT warming up, as in the first seconds of an app (a
    /// NativeAOT app has none), not the drag's cost. When it happens depends on what else the process compiled before,
    /// so a fixed number of drags warmed up enough when the test ran alone and not after the other timed tests.
    /// </para>
    /// </remarks>
    [Fact]
    public void Resizing_lays_a_long_part_out_again_within_a_frame_and_keeps_the_place()
    {
        SkipUnlessOptimized();
        using var ui = Open(MakeBook(parts: 1, paragraphs: 300));
        var session = ui.State.Reading.Peek()!;
        ui.View.Resize(new Size(790, 700));
        ui.Frames();
        for (var i = 0; i < 40; i++) Turn(ui, Key.ArrowRight);
        var place = session.Offset.Peek();

        var started = 0L;
        var times = new List<double>();
        ui.View.FrameProduced += (_, _) => times.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        // Below the column's widest (the app's 680 points) and down to the window's minimum, so every step lays the
        // text out at a new width.
        void Drag()
        {
            for (var width = 780; width >= (int)BooksWindow.MinSize.Width; width -= 10) Frame(width);
            for (var width = (int)BooksWindow.MinSize.Width + 10; width <= 790; width += 10) Frame(width);
        }
        var steps = 0;
        void Frame(int width)
        {
            steps++;
            started = Stopwatch.GetTimestamp();
            ui.View.Resize(new Size(width, 700));
            ui.Platform.RenderFrames();
            ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
        }

        // Drags until one compiles nothing on the UI thread.
        var warmUps = 0;
        long compiled;
        do
        {
            compiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
            Drag();
            warmUps++;
        }
        while (System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) != compiled && warmUps < 20);
        compiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true);
        var fastest = new List<double>();
        var all = new List<double>();
        for (var drag = 0; drag < Drags; drag++)
        {
            times.Clear();
            steps = 0;
            Drag();
            Assert.True(times.Count == steps, $"Each of the drag's {steps} steps made a frame: {times.Count} frames.");
            all.AddRange(times);
            if (drag == 0) fastest.AddRange(times);
            else for (var i = 0; i < steps; i++) fastest[i] = Math.Min(fastest[i], times[i]);
        }
        compiled = System.Runtime.JitInfo.GetCompiledMethodCount(currentThread: true) - compiled;
        ui.Frames();
        times = fastest;
        times.Sort();
        all.Sort();
        var ninth = times[(int)Math.Ceiling(times.Count * 0.9) - 1];
        var measured = $"{times.Count} steps, the fastest of {Drags} drags each: median {times[times.Count / 2]:F2} ms, nine in ten within {ninth:F2} ms, slowest {times[^1]:F2} ms; all the drags' frames: median {all[all.Count / 2]:F2} ms, slowest {all[^1]:F2} ms; {warmUps} drags to warm up, {compiled} methods compiled on the UI thread after them";
        output.WriteLine(measured);
        Assert.True(ninth < 8.3, $"One step in ten or more of the drag took the UI thread longer than a 120 Hz frame each time: {measured}.");
        Assert.Equal(place, session.Offset.Peek());
    }

    /// <summary>
    /// Reading on past the end of a long part: the next part was made ready while the reader read this one, so it
    /// shows at once, and the part after it is made ready in the time it takes to read a page.
    /// </summary>
    /// <remarks>
    /// Each part here is some 100 pages (300 paragraphs). On an M5 Pro making one ready (converting its XHTML and
    /// laying it out, on the book's worker) takes 17 to 29 ms; the budget is a second, far less than a page's reading.
    /// </remarks>
    [Fact]
    public void The_next_part_shows_at_once_and_the_one_after_is_ready_within_a_second()
    {
        SkipUnlessOptimized();
        using var ui = Open(MakeBook(parts: 6, paragraphs: 300));
        var session = ui.State.Reading.Peek()!;
        var neighbors = new List<double>();
        for (var part = 0; part < 5; part++)
        {
            ui.Press(Key.End);
            var clock = Stopwatch.StartNew();
            Turn(ui, Key.ArrowRight);
            Assert.True(session.Moving.IsCompleted, "The next part was ready: nothing to wait for.");
            Assert.Equal(part + 1, session.Position!.Value.Part);
            var shown = clock.Elapsed.TotalMilliseconds;
            clock.Restart();
            ui.WaitFor(session.MakingNeighbors);
            neighbors.Add(clock.Elapsed.TotalMilliseconds);
            output.WriteLine($"Part {part + 2}: shown in {shown:F1} ms with its slide; the part after it ready {neighbors[^1]:F1} ms later");
        }
        // The first crossing also warms the JIT up.
        Assert.True(neighbors.Skip(1).Max() < 1000, $"Making a part ready took {neighbors.Skip(1).Max():F0} ms.");
    }

    /// <summary>
    /// A long read, as a soak: page by page through a whole book (crossing every part), then back to its start from
    /// the contents, again and again. Memory stays as it was after the first reads: the parts not near the reader are
    /// let go, and what each page and part needs is reused.
    /// </summary>
    /// <remarks>
    /// Eight reads of eight parts of some 29 pages each (1848 turns, each sliding its page over several frames, and the
    /// place saved as it would be): on an M5 Pro the managed heap after each read, once collected, stays within 7 KB of
    /// 19.77 MB. Each turn also checks that the reader moved, so the soak can't pass by standing still.
    /// </remarks>
    [Fact]
    public void Reading_a_book_through_again_and_again_keeps_memory_as_it_was()
    {
        // Each turn is rendered by the CPU, which unoptimized takes minutes over the soak's 30,000 frames.
        SkipUnlessOptimized();
        using var ui = Open(MakeBook(parts: 8, paragraphs: 90));
        var session = ui.State.Reading.Peek()!;
        var pages = 0;

        void ReadThrough()
        {
            while (session.Position!.Value.Part < 7 || !ui.Footer().EndsWith("Last page in this chapter", StringComparison.Ordinal))
            {
                var before = (session.Position, ui.Footer());
                Turn(ui, Key.ArrowRight);
                ui.WaitFor(session.Moving);
                Assert.NotEqual(before, (session.Position, ui.Footer()));
                Assert.NotEqual(before.Position, session.Position);
                pages++;
            }
            ui.Click("Contents", AccessibilityRole.ToggleButton);
            ui.Click("Part 1", AccessibilityRole.Button);
            ui.WaitFor(session.Moving);
            Assert.Equal(new ReadingPosition(0, 0), session.Position);
            ui.WaitFor(session.MakingNeighbors);
        }

        var heaps = new List<long>();
        var caches = new List<Cis.Graphics.RendererCaches>();
        const int Reads = 8;
        for (var read = 0; read < Reads; read++)
        {
            ReadThrough();
            ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2));
            ui.WaitFor(session.LastSave);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            heaps.Add(GC.GetTotalMemory(forceFullCollection: true));
            caches.Add(ui.View.Statistics.Caches);
        }
        output.WriteLine($"{pages} pages turned over {Reads} reads; managed heap after each: {string.Join(", ", heaps.Select(h => $"{h / 1024} KB"))}");
        output.WriteLine($"of which the renderer's caches: {string.Join(", ", caches.Select(c => $"{c.Managed / 1024} KB (masks {c.Masks.Managed / 1024}, color {c.ColorGlyphs.Managed / 1024}, large {c.LargeMasks.Managed / 1024}, shadows {c.Shadows.Managed / 1024})"))}");

        // The first reads warm up (the JIT, buffers growing to their size); after them the heap holds steady.
        AssertBounded(heaps, warmUp: 2, "reads of the book");
    }

    /// <summary>
    /// The whole round, again and again: open the book from the shelf, read on into its next part, resize the window
    /// and set it back, scroll and go back to pages, mark a page and unmark it, search, and close the book. Nothing a
    /// closed book used is kept: each closed session is collected, and memory holds steady once warmed up.
    /// </summary>
    /// <remarks>
    /// On an M5 Pro the managed heap after each round, once collected, settles at some 13.7 MB, and where it settles may
    /// still come in steps of some 20 to 30 KB at rounds that differ from run to run, up to 50 KB over twelve rounds with
    /// six runs at once (what they are wasn't pinned down). Steps of some 170 KB, up to 400 KB in all, and drops of 540 KB
    /// once came on top, more often the busier the machine: a book's parts were laid out on whichever pool thread was
    /// free, and text layout keeps its scratch buffers per thread, so each of those threads kept a set until the pool let
    /// it go (counted in heap dumps taken at each step). Books' workers have threads of their own now
    /// (<see cref="Threading.ExclusiveWorker{T}"/>). The bound allows the small steps and no more; a closed book that was kept
    /// would hold its parts' layouts, megabytes.
    /// </remarks>
    [Fact]
    public void Opening_reading_resizing_searching_and_closing_a_book_again_and_again_keeps_memory_as_it_was()
    {
        SkipUnlessOptimized();
        using var ui = Open(MakeBook(parts: 3, paragraphs: 30));
        ui.Click("‹ Library", AccessibilityRole.Button);

        // A round, giving its session only weakly, so that once closed nothing here keeps it.
        WeakReference Round()
        {
            // Opened where it was left, then back to the start from the contents, and read on into the next part.
            var session = ui.OpenFromShelf("Long");
            ui.WaitFor(session.MakingNeighbors);
            ui.Click("Contents", AccessibilityRole.ToggleButton);
            ui.Click("Part 1", AccessibilityRole.Button);
            ui.WaitFor(session.Moving);
            Assert.Equal(new ReadingPosition(0, 0), session.Position);
            while (session.Position!.Value.Part == 0)
            {
                Turn(ui, Key.ArrowRight);
                ui.WaitFor(session.Moving);
            }
            for (var i = 0; i < 3; i++) Turn(ui, Key.ArrowRight);
            var place = session.Offset.Peek();

            ui.View.Resize(new Size(640, 560));
            ui.Frames();
            ui.View.Resize(new Size(1000, 700));
            ui.Frames();
            ui.Click("Scroll", AccessibilityRole.RadioButton);
            ui.Click("Pages", AccessibilityRole.RadioButton);
            Assert.InRange(place - session.Offset.Peek(), 0, 2000);

            ui.Click("Add Bookmark", AccessibilityRole.Button);
            ui.WaitUntil(() => session.Bookmarks.Peek().Length == 1);
            ui.Click("Remove Bookmark", AccessibilityRole.Button);
            ui.WaitUntil(() => session.Bookmarks.Peek().IsEmpty);

            // A passage highlighted, noted, and taken away again.
            ui.Do(() => session.AddHighlight(place, place + 200, HighlightColor.Blue));
            var highlight = Assert.Single(session.Highlights.Peek());
            ui.Do(() => session.Annotate(highlight.Id, "A note."));
            ui.Do(() => session.RemoveHighlight(highlight.Id));

            ui.Click("Search Book", AccessibilityRole.Button);
            ui.View.SendText("fortune");
            ui.Frames();
            ui.Platform.AdvanceTime(Reading.BookSearch.TypingPause);
            ui.WaitUntil(() => !session.Search.Searching.Peek() && session.Search.Searched.Peek() == "fortune");
            Assert.NotEmpty(session.Search.Hits.Peek());
            // The first place found, gone to (the book's sentences repeat, so others read the same).
            var first = session.Search.Hits.Peek()[0];
            ui.Click(ui.Nodes().First(node => node.Label == $"Part 1: {first.Before}{first.Match}{first.After}").Bounds.Center);
            ui.WaitFor(session.Moving);
            Assert.Equal(first.Position, session.Position);
            // Escape clears the words, and again puts the search away.
            ui.Press(Key.Escape);
            ui.Press(Key.Escape);

            ui.Click("‹ Library", AccessibilityRole.Button);
            ui.WaitFor(session.DisposeAsync().AsTask());
            ui.Platform.AdvanceTime(TimeSpan.FromSeconds(2));
            ui.Frames();
            return new WeakReference(session);
        }

        var heaps = new List<long>();
        var sessions = new List<WeakReference>();
        var roundCaches = new List<Cis.Graphics.RendererCaches>();
        const int Rounds = 12;
        for (var round = 0; round < Rounds; round++)
        {
            sessions.Add(Round());
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            heaps.Add(GC.GetTotalMemory(forceFullCollection: true));
            roundCaches.Add(ui.View.Statistics.Caches);
        }
        output.WriteLine($"Managed heap after each of {Rounds} rounds: {string.Join(", ", heaps.Select(h => $"{h / 1024} KB"))}");
        output.WriteLine($"of which the renderer's caches: {string.Join(", ", roundCaches.Select(c => $"{c.Managed / 1024} KB (masks {c.Masks.Managed / 1024}, color {c.ColorGlyphs.Managed / 1024}, large {c.LargeMasks.Managed / 1024}, shadows {c.Shadows.Managed / 1024})"))}");

        // A session just closed may still have work on its way back to the UI thread, started on another thread before it
        // closed, whose callback holds it until it runs: under load the last round's session was once found held by one
        // posted callback, and collected once it ran. So what comes back runs until every closed session is collected;
        // one that is kept for good fails when the wait runs out.
        ui.Platform.RunUntil(() =>
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            return sessions.TrueForAll(session => !session.IsAlive);
        }, expression: "every closed book's session to be collected (one kept would hold its parts' layouts)");
        // The first rounds warm up (the JIT, caches and buffers growing to their size); after them the heap holds steady.
        AssertBounded(heaps, warmUp: 3, "rounds");
    }

    /// <summary>
    /// Fails if the heap grew: after <paramref name="warmUp"/> samples, the median of the later half of them may be at
    /// most 128 KB above the earlier half's, as the gallery's soak judges, once the one largest step up between two
    /// samples, of 512 KB at most, is taken out. A leak grows every sample, so what is left of it still moves the medians
    /// apart. Noise in one sample moves neither median.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The step is the runtime's: its shared array pools (<c>ArrayPool&lt;T&gt;.Shared</c>, which .NET's own readers rent from)
    /// let go of what wasn't rented for a while as the garbage is collected, by the clock and by how short of memory the
    /// machine is, and have it again with the next rent. On an M5 Pro they hold some 390 KB, and the heap steps down by
    /// 380 KB and then by 250 KB where the reads are slow enough, never up; where the machine counts as short of memory
    /// (<c>DOTNET_GCHighMemPercent=1</c>) they stay empty, and the heap within 12 KB over seven reads in each of six runs.
    /// On CI's runner it once stepped up by 396 KB at the sixth of eight reads, and down by 278 KB at the last.
    /// </para>
    /// <para>
    /// Unlike the gallery's soak, the heaps here are not measured without the renderer's caches: the soaks print those
    /// beside the heaps, and they fill in the first read or round and then hold (1 MB of mask atlas and 20 KB of shadows
    /// over the reads, 1.5 MB over the rounds, on an M5 Pro).
    /// </para>
    /// </remarks>
    private static void AssertBounded(List<long> heaps, int warmUp, string what)
    {
        var grown = Growth([.. heaps.Skip(warmUp)]);
        Assert.True(grown < MostGrowth,
            $"The heap grew by {grown / 1024} KB, its largest step left out, over {heaps.Count - warmUp} {what}: {string.Join(", ", heaps.Select(h => $"{h / 1024} KB"))}.");
    }

    private const long MostGrowth = 128 * 1024;
    private const long LargestStep = 512 * 1024;

    // How far the later half's median is above the earlier half's, without the largest step up.
    private static long Growth(long[] heaps)
    {
        var (at, step) = (0, 0L);
        for (var i = 1; i < heaps.Length; i++)
        {
            if (heaps[i] - heaps[i - 1] > step) (at, step) = (i, heaps[i] - heaps[i - 1]);
        }
        if (step <= LargestStep)
        {
            for (var i = at; i < heaps.Length; i++) heaps[i] -= step;
        }
        var half = heaps.Length / 2;
        return Median(heaps[half..]) - Median(heaps[..half]);

        static long Median(long[] values)
        {
            Array.Sort(values);
            var middle = values.Length / 2;
            return values.Length % 2 == 1 ? values[middle] : (values[middle - 1] + values[middle]) / 2;
        }
    }

    [Theory]
    // Seen on CI, and on an M5 Pro with slow reads: the runtime's pools.
    [InlineData(false, 23320, 23320, 23320, 23716, 23716, 23438)]
    [InlineData(false, 22128, 22128, 21747, 21498, 21496, 21493)]
    // A leak at every read, by itself and with such a step beside it.
    [InlineData(true, 22000, 22064, 22128, 22192, 22256, 22320)]
    [InlineData(true, 22000, 22064, 22128, 22592, 22656, 22720)]
    // A step larger than the pools', and two of them.
    [InlineData(true, 22000, 22000, 22000, 23000, 23000, 23000)]
    [InlineData(true, 22000, 22000, 22000, 22300, 22600, 22600)]
    public void Memory_that_keeps_growing_is_told_from_a_step_of_the_runtimes_pools(bool grows, params int[] kilobytes) =>
        Assert.Equal(grows, Growth([.. kilobytes.Select(size => size * 1024L)]) >= MostGrowth);

    /// <summary>Skips a test in unoptimized builds, which take several times as long.</summary>
    private static void SkipUnlessOptimized()
    {
#if DEBUG
        Assert.Skip("Timed in optimized builds: dotnet test -c Release.");
#endif
    }

    public void Dispose() => _folder.Delete(recursive: true);
}
