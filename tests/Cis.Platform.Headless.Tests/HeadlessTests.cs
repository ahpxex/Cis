using Cis.Graphics;
using Cis.Graphics.Rasterization;
using Cis.Rendering.Software;
using Cis.Testing;

namespace Cis.Platform.Headless.Tests;

/// <summary>The platform contract, as the headless backend implements it.</summary>
public partial class HeadlessTests
{
    /// <summary>Records every call and draws a full-view rectangle in <see cref="Fill"/>.</summary>
    private sealed class RecordingHandler : IViewHandler
    {
        private readonly DrawingContext _context = new();

        public List<string> Calls { get; } = [];
        public List<Scene> Scenes { get; } = [];
        public List<FrameTiming> Timings { get; } = [];
        public List<PointerEvent> Pointers { get; } = [];
        public Color Fill { get; set; } = Colors.Red;
        public Rect? Damage { get; set; }
        public bool AllowClose { get; set; } = true;
        public Action? DuringFrame { get; set; }
        public HeadlessView? View { get; set; }

        /// <summary>A shape filled over the background in every frame: none by default.</summary>
        public Cis.Graphics.Path? Shape { get; set; }

        public void OnMetricsChanged(in ViewMetrics metrics) => Calls.Add($"metrics {metrics.Size.Width}x{metrics.Size.Height}@{metrics.Scale}");

        /// <summary>How far the mouse moved while the view had the pointer locked.</summary>
        public List<PointerMotion> Motions { get; } = [];

        public void OnPointerMotion(in PointerMotion motion) => Motions.Add(motion);

        public void OnPointerLockEnded() => Calls.Add("pointer lock ended");

        public void OnColorSchemeChanged(ColorScheme scheme) => Calls.Add($"scheme {scheme}");

        public void OnScrollBarStyleChanged(ScrollBarStyle style) => Calls.Add($"scroll bars {style}");

        public void OnReducesMotionChanged(bool reduces) => Calls.Add($"reduces motion {reduces}");

        public void OnContrastChanged(in ContrastPreference contrast) => Calls.Add($"contrast {contrast}");

        public void OnTextScaleChanged(float scale) => Calls.Add($"text scale {scale}");

        /// <summary>The placements the view told, apart from <see cref="Calls"/>: a resize tells one after its metrics.</summary>
        public List<WindowPlacement> Placements { get; } = [];

        public void OnPlacementChanged(in WindowPlacement placement) => Placements.Add(placement);

        /// <summary>Where the system placed the view, a popup window it places itself (null where it took it off the screen); each is in <see cref="Calls"/> too.</summary>
        public List<Rect?> PopupPlacements { get; } = [];

        public void OnPopupPlaced(Rect? bounds)
        {
            Calls.Add(bounds is { } placed ? $"placed {placed.X},{placed.Y} {placed.Width}x{placed.Height}" : "dismissed");
            PopupPlacements.Add(bounds);
        }

        /// <summary>Where the window's title bar is, when it is overlaid: none by default.</summary>
        public Func<Point, bool> IsTitleBar { get; set; } = _ => false;

        public WindowRegion HitTestWindow(Point position)
        {
            Calls.Add($"hit test {position.X},{position.Y}");
            return IsTitleBar(position) ? WindowRegion.TitleBar : WindowRegion.Content;
        }

        /// <summary>Runs as each pointer event is handled (after it is recorded): a handler starting a drag from it, say.</summary>
        public Action<PointerEvent>? DuringPointer { get; set; }

        public void OnPointer(in PointerEvent e)
        {
            Calls.Add($"pointer {e.Kind}");
            Pointers.Add(e);
            DuringPointer?.Invoke(e);
        }

        public void OnScroll(in ScrollEvent e) => Calls.Add($"scroll {e.Delta.Y}");

        public void OnGesture(in GestureEvent e) => Calls.Add($"gesture {e.Kind}");

        /// <summary>The drags the view delivered, apart from <see cref="Calls"/>, and what the handler answers them with.</summary>
        public List<DragEvent> Drags { get; } = [];

        public DropEffects DropAnswer { get; set; }

        public DropEffects OnDrag(in DragEvent e)
        {
            Drags.Add(e);
            return DropAnswer;
        }

        /// <summary>The Edit menu's commands the handler takes (each asked and performed is in <see cref="Calls"/>).</summary>
        public HashSet<EditCommand> EditCommandsTaken { get; } = [];

        public bool OnEditCommand(EditCommand command, bool perform)
        {
            Calls.Add($"edit {command} {(perform ? "perform" : "ask")}");
            return EditCommandsTaken.Contains(command);
        }

        /// <summary>Whether the handler uses the keys it gets (all but <see cref="Key.Unidentified"/>), or leaves them all.</summary>
        public bool UsesKeys { get; set; } = true;

        public bool OnKey(in KeyEvent e)
        {
            Calls.Add($"key {e.Kind} {e.Key}");
            return UsesKeys && e.Key != Key.Unidentified;
        }

        public void OnFocusChanged(bool focused) => Calls.Add($"focus {focused}");

        public void OnVisibilityChanged(bool visible) => Calls.Add($"visible {visible}");

        public Rect? OnFrame(Scene target, in FrameTiming timing)
        {
            Calls.Add("frame");
            Scenes.Add(target);
            Timings.Add(timing);
            DuringFrame?.Invoke();
            var size = View?.Metrics.Size ?? new Size(1, 1);
            _context.FillRectangle(new Rect(0, 0, size.Width, size.Height), Fill);
            if (Shape is { } shape) _context.FillPath(shape, Colors.Black);
            _context.FinishScene(target, Colors.White);
            return Damage;
        }

        public bool OnCloseRequested()
        {
            Calls.Add("close requested");
            return AllowClose;
        }

        public Action? OnClosedCalled { get; set; }

        public void OnClosed()
        {
            Calls.Add("closed");
            OnClosedCalled?.Invoke();
        }

        public IAccessibilityTree? Accessibility => null;
    }

    private static (HeadlessPlatform Platform, HeadlessView View, RecordingHandler Handler) Open(HeadlessOptions? options = null, Size? size = null)
    {
        var platform = new HeadlessPlatform(options);
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Title = "test", Size = size ?? new Size(20, 10) }, handler);
        handler.View = view;
        return (platform, view, handler);
    }

    private static (byte B, byte G, byte R, byte A) PixelAt(HeadlessView view, int x, int y)
    {
        var i = ((y * view.PixelWidth) + x) * 4;
        return (view.Pixels[i], view.Pixels[i + 1], view.Pixels[i + 2], view.Pixels[i + 3]);
    }

    [Fact]
    public void A_new_view_produces_its_first_frame_without_a_request_and_nothing_more()
    {
        var (platform, view, handler) = Open();
        Assert.Empty(handler.Calls); // the handler is not called while the view is being created
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal(0, platform.RenderFrames());
        Assert.Equal(["frame"], handler.Calls);
        Assert.Equal((20, 10), (view.PixelWidth, view.PixelHeight));
        Assert.Equal(PixelAt(view, 0, 0), PixelAt(view, 19, 9));
        Assert.Equal(255, PixelAt(view, 5, 5).R);
    }

    [Fact]
    public void A_view_opens_in_the_systems_appearance_and_hears_when_it_changes()
    {
        var (_, light, _) = Open();
        Assert.Equal(ColorScheme.Light, light.ColorScheme);
        var (platform, view, handler) = Open(new HeadlessOptions { ColorScheme = ColorScheme.Dark });
        Assert.Equal(ColorScheme.Dark, view.ColorScheme);
        platform.RenderFrames();
        handler.Calls.Clear();

        view.SetColorScheme(ColorScheme.Dark);
        Assert.Empty(handler.Calls);
        view.SetColorScheme(ColorScheme.Light);
        Assert.Equal(["scheme Light"], handler.Calls);
        Assert.Equal(ColorScheme.Light, view.ColorScheme);
        // No frame of its own: the handler asks for one if what it shows follows the appearance.
        Assert.Equal(0, platform.RenderFrames());
    }

    [Fact]
    public void A_view_shows_scroll_bars_as_the_system_does_and_hears_when_that_changes()
    {
        var (_, overlaid, _) = Open();
        Assert.Equal(ScrollBarStyle.Overlay, overlaid.ScrollBarStyle);
        var (platform, view, handler) = Open(new HeadlessOptions { ScrollBarStyle = ScrollBarStyle.Always });
        Assert.Equal(ScrollBarStyle.Always, view.ScrollBarStyle);
        platform.RenderFrames();
        handler.Calls.Clear();

        view.SetScrollBarStyle(ScrollBarStyle.Always);
        Assert.Empty(handler.Calls);
        view.SetScrollBarStyle(ScrollBarStyle.Overlay);
        Assert.Equal(["scroll bars Overlay"], handler.Calls);
        Assert.Equal(ScrollBarStyle.Overlay, view.ScrollBarStyle);
        Assert.Equal(0, platform.RenderFrames());
    }

    [Fact]
    public void A_view_says_whether_the_user_asks_for_less_motion_and_hears_when_that_changes()
    {
        var (_, moving, _) = Open();
        Assert.False(moving.ReducesMotion);
        var (platform, view, handler) = Open(new HeadlessOptions { ReducesMotion = true });
        Assert.True(view.ReducesMotion);
        platform.RenderFrames();
        handler.Calls.Clear();

        view.SetReducesMotion(true);
        Assert.Empty(handler.Calls);
        view.SetReducesMotion(false);
        Assert.Equal(["reduces motion False"], handler.Calls);
        Assert.False(view.ReducesMotion);
        Assert.Equal(0, platform.RenderFrames());
    }

    [Fact]
    public void A_view_says_what_the_user_asks_of_contrast_and_hears_when_that_changes()
    {
        var (_, standard, _) = Open();
        Assert.Equal(ContrastPreference.Standard, standard.Contrast);
        Assert.False(standard.Contrast.IsIncreased);
        Assert.Null(standard.Contrast.Colors);
        var (platform, view, handler) = Open(new HeadlessOptions { Contrast = ContrastPreference.Increased });
        Assert.True(view.Contrast.IsIncreased);
        Assert.Null(view.Contrast.Colors);
        platform.RenderFrames();
        handler.Calls.Clear();

        view.SetContrast(ContrastPreference.Increased);
        Assert.Empty(handler.Calls);
        // A theme of the system's: its colors, and more contrast with them.
        var black = new HighContrastColors(Colors.Black, Colors.White, Color.FromRgb(0x1A, 0xEB, 0xFF), Colors.Black,
            Color.FromRgb(0xFF, 0xFF, 0x00), Color.FromRgb(0x3F, 0xF2, 0x3F), Colors.Black, Colors.White);
        view.SetContrast(ContrastPreference.HighContrast(black));
        Assert.Equal(["contrast High contrast (dark)"], handler.Calls);
        Assert.True(view.Contrast.IsIncreased);
        Assert.Equal(black, view.Contrast.Colors);
        Assert.True(black.IsDark);
        // Another theme is another contrast, though both are on.
        var white = black with { Window = Colors.White, WindowText = Colors.Black, ButtonFace = Colors.White, ButtonText = Colors.Black };
        Assert.False(white.IsDark);
        view.SetContrast(ContrastPreference.HighContrast(white));
        view.SetContrast(ContrastPreference.HighContrast(white));
        view.SetContrast(ContrastPreference.Standard);
        Assert.Equal(["contrast High contrast (dark)", "contrast High contrast (light)", "contrast Standard"], handler.Calls);
        // No frame is asked for: the handler asks if what it shows follows.
        Assert.Equal(0, platform.RenderFrames());
    }

    [Fact]
    public void A_view_says_the_users_text_size_and_hears_when_it_changes()
    {
        var (_, standard, _) = Open();
        Assert.Equal(1, standard.TextScale);
        var (platform, view, handler) = Open(new HeadlessOptions { TextScale = 1.5f });
        Assert.Equal(1.5f, view.TextScale);
        platform.RenderFrames();
        handler.Calls.Clear();

        view.SetTextScale(1.5f);
        Assert.Empty(handler.Calls);
        view.SetTextScale(2.25f);
        view.SetTextScale(2.25f);
        view.SetTextScale(1);
        Assert.Equal(["text scale 2.25", "text scale 1"], handler.Calls);
        Assert.Equal(1, view.TextScale);
        // No frame is asked for: the handler asks if what it shows follows.
        Assert.Equal(0, platform.RenderFrames());

        // A scale is positive and finite, as a platform reports it.
        foreach (var wrong in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => view.SetTextScale(wrong));
            Assert.Throws<ArgumentOutOfRangeException>(() => new HeadlessPlatform(new HeadlessOptions { TextScale = wrong }));
        }
        Assert.Equal(["text scale 2.25", "text scale 1"], handler.Calls);
    }

    [Fact]
    public void An_overlaid_title_bar_adds_its_strip_to_the_top_of_a_windows_safe_area()
    {
        var (platform, standard, _) = Open(new HeadlessOptions { SafeArea = new Thickness(0, 4, 0, 6) });
        Assert.Equal(TitleBarStyle.Standard, standard.TitleBar);
        var overlaid = (HeadlessView)platform.CreateView(new ViewOptions { TitleBar = TitleBarStyle.Overlay }, new RecordingHandler());
        Assert.Equal(TitleBarStyle.Overlay, overlaid.TitleBar);
        Assert.Equal(new Thickness(0, 28, 0, 6), overlaid.Metrics.SafeArea);
        Assert.Equal(new Thickness(0, 4, 0, 6), standard.Metrics.SafeArea);

        // A view filling a phone's screen has no title bar to overlay.
        var single = new HeadlessPlatform(new HeadlessOptions { SupportsMultipleViews = false, ScreenSize = new Size(40, 80) });
        var view = (HeadlessView)single.CreateView(new ViewOptions { TitleBar = TitleBarStyle.Overlay }, new RecordingHandler());
        Assert.Equal(Thickness.Zero, view.Metrics.SafeArea);
    }

    [Fact]
    public void Timers_fire_on_the_platform_clock_when_it_moves_each_at_its_time_in_order()
    {
        var platform = new HeadlessPlatform();
        var dispatcher = platform.Dispatcher;
        var fired = new List<string>();
        void Log(string what) => fired.Add($"{what}@{platform.Time.TotalMilliseconds}");
        using var late = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(300), () => Log("late"));
        using var early = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(100), () => Log("early"));
        using var tied = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(100), () => Log("tied"));
        using var ticks = dispatcher.StartTimer(TimeSpan.FromMilliseconds(120), () => Log("tick"));
        using var cancelled = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(50), () => Log("cancelled"));
        cancelled.Dispose();

        // Nothing runs until the clock moves, and the clock moves only when told.
        Assert.Equal(0, platform.RunPending());
        Assert.Empty(fired);
        platform.AdvanceTime(TimeSpan.FromMilliseconds(99));
        Assert.Empty(fired);
        // One long move: each at its own time, a repeating timer as often as it falls due.
        platform.AdvanceTime(TimeSpan.FromMilliseconds(301));
        Assert.Equal(["early@100", "tied@100", "tick@120", "tick@240", "late@300", "tick@360"], fired);
        Assert.Equal(TimeSpan.FromMilliseconds(400), platform.Time);

        // A timer set from a callback fires on the same move if it falls due by then; one a callback disposes doesn't.
        fired.Clear();
        ticks.Dispose();
        IDisposable? doomed = null;
        using var chain = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(10), () =>
        {
            Log("first");
            _ = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(10), () => Log("second"));
            doomed!.Dispose();
        });
        doomed = dispatcher.PostDelayed(TimeSpan.FromMilliseconds(15), () => Log("doomed"));
        platform.AdvanceTime(TimeSpan.FromMilliseconds(50));
        Assert.Equal(["first@410", "second@420"], fired);
    }

    [Fact]
    public void The_dispatcher_reports_the_time_from_where_the_clock_started_in_UTC()
    {
        var start = new DateTimeOffset(2026, 12, 9, 23, 59, 30, TimeSpan.FromHours(8));
        var platform = new HeadlessPlatform(new HeadlessOptions { StartTime = start });
        var time = platform.Dispatcher.Time;
        Assert.Equal(start, time.GetUtcNow());
        Assert.Equal(new DateTime(2026, 12, 9, 15, 59, 30), time.GetLocalNow().DateTime);
        var before = time.GetTimestamp();

        platform.AdvanceTime(TimeSpan.FromHours(9));
        Assert.Equal(start.AddHours(9), time.GetUtcNow());
        Assert.Equal(TimeSpan.FromHours(9), time.GetElapsedTime(before));
        // The default start, so tests that don't say still see the same days.
        Assert.Equal(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), new HeadlessPlatform().Dispatcher.Time.GetUtcNow());
    }

    [Fact]
    public void An_await_in_app_code_resumes_on_the_platform_thread_when_the_test_next_pumps()
    {
        var (platform, view, handler) = Open();
        var thread = Environment.CurrentManagedThreadId;
        var outside = SynchronizationContext.Current;
        var steps = new List<string>();
        var work = new TaskCompletionSource();
        handler.DuringFrame = async () =>
        {
            steps.Add("before");
            await work.Task;
            steps.Add(Environment.CurrentManagedThreadId == thread ? "after, on the platform thread" : "after, elsewhere");
        };
        view.RequestFrame();
        platform.RenderFrames();
        // The caller's own context is back, and the rest of the handler waits for the test to pump.
        Assert.Same(outside, SynchronizationContext.Current);
        Assert.Equal(["before"], steps);

        // Work done elsewhere finishing doesn't run it either: it is posted.
        work.SetResult();
        Assert.Equal(["before"], steps);
        platform.RunPending();
        Assert.Equal(["before", "after, on the platform thread"], steps);
    }

    [Fact]
    public void Running_until_a_condition_waits_for_work_other_threads_post_and_fails_after_the_timeout()
    {
        var platform = new HeadlessPlatform();
        var done = false;
        // Posted work starts work elsewhere, which posts its result back.
        platform.Dispatcher.Post(() => _ = Task.Run(() => platform.Dispatcher.Post(() => done = true)));
        platform.RunUntil(() => done);
        Assert.True(done);
        // It neither moves the clock nor waits for a condition that already holds.
        Assert.Equal(TimeSpan.Zero, platform.Time);
        platform.RunUntil(() => true, TimeSpan.Zero);

        var timeout = Assert.Throws<TimeoutException>(() => platform.RunUntil(() => !done, TimeSpan.FromMilliseconds(20)));
        Assert.Contains("() => !done", timeout.Message, StringComparison.Ordinal);

        platform.Dispatcher.Post(() => throw new InvalidOperationException("posted work failed"));
        var failure = Assert.Throws<InvalidOperationException>(() => platform.RunUntil(() => false));
        Assert.Equal("posted work failed", failure.Message);
    }

    /// <summary>
    /// A task done on another thread without anything posted (a worker thread's own task, the thread pool after an
    /// <c>await</c> with <c>ConfigureAwait(false)</c>) wakes a wait for it. Waiting on the condition <c>task.IsCompleted</c>
    /// slept to its limit when the task was done after the condition was checked, which a busy machine made likely: a
    /// closing book's session hung the books tests on CI that way. Here only the task's completion can end the waits,
    /// and their limits are far longer than finishing takes, so a wait that isn't woken fails.
    /// </summary>
    [Fact]
    public void Waiting_for_a_task_wakes_when_another_thread_finishes_it_without_posting_anything()
    {
        var platform = new HeadlessPlatform();
        Task FinishedElsewhere(bool fails = false)
        {
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            new Thread(() =>
            {
                Thread.Sleep(100);
                if (fails) finished.SetException(new InvalidOperationException("the work failed"));
                else finished.SetResult();
            }).Start();
            return finished.Task;
        }

        var task = FinishedElsewhere();
        platform.RunUntil(task, TimeSpan.FromSeconds(20));
        Assert.True(task.IsCompletedSuccessfully);
        var real = System.Diagnostics.Stopwatch.StartNew();
        task = FinishedElsewhere();
        platform.RunInRealTime(task, TimeSpan.FromSeconds(20));
        Assert.True(task.IsCompletedSuccessfully);
        // Running in real time moves the clock only as far as real time went, not to the wait's limit.
        Assert.True(platform.Time <= real.Elapsed);

        // A task that fails is done too: the wait returns, and what it threw is the caller's to read.
        task = FinishedElsewhere(fails: true);
        platform.RunUntil(task, TimeSpan.FromSeconds(20));
        Assert.Equal("the work failed", Assert.Throws<InvalidOperationException>(() => task.GetAwaiter().GetResult()).Message);

        var never = new TaskCompletionSource().Task;
        var timeout = Assert.Throws<TimeoutException>(() => platform.RunUntil(never, TimeSpan.FromMilliseconds(20)));
        Assert.Contains("never to be done", timeout.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Running_in_real_time_fires_timers_when_they_fall_due_and_runs_what_other_threads_post()
    {
        var platform = new HeadlessPlatform();
        var fired = TimeSpan.MinValue;
        using var timer = platform.Dispatcher.PostDelayed(TimeSpan.FromMilliseconds(80), () => fired = platform.Time);
        var posted = false;
        _ = Task.Run(() => platform.Dispatcher.Post(() => posted = true), TestContext.Current.CancellationToken);
        var real = System.Diagnostics.Stopwatch.StartNew();
        platform.RunInRealTime(() => posted && fired != TimeSpan.MinValue);

        // The timer fired at its time on the platform's clock, once that much real time had passed.
        Assert.Equal(TimeSpan.FromMilliseconds(80), fired);
        Assert.True(real.Elapsed >= TimeSpan.FromMilliseconds(80));
        Assert.True(platform.Time >= TimeSpan.FromMilliseconds(80) && platform.Time <= real.Elapsed);

        var timeout = Assert.Throws<TimeoutException>(() => platform.RunInRealTime(() => false, TimeSpan.FromMilliseconds(30)));
        Assert.Contains("() => false", timeout.Message, StringComparison.Ordinal);
        using var failing = platform.Dispatcher.PostDelayed(TimeSpan.FromMilliseconds(10), () => throw new InvalidOperationException("the timer failed"));
        Assert.Equal("the timer failed", Assert.Throws<InvalidOperationException>(() => platform.RunInRealTime(() => false)).Message);
    }

    [Fact]
    public void Posted_work_runs_when_the_platform_moves_on_and_each_platform_keeps_its_own()
    {
        var first = new HeadlessPlatform();
        var second = new HeadlessPlatform();
        var ran = new List<string>();
        first.Dispatcher.Post(() => ran.Add("first"));
        second.Dispatcher.Post(() =>
        {
            ran.Add("second");
            // Posting more leaves it for the next pass, as an event loop does.
            second.Dispatcher.Post(() => ran.Add("second again"));
        });
        Assert.NotSame(first.Dispatcher, second.Dispatcher);
        Assert.False(Threading.Dispatcher.IsInitialized);

        Assert.Equal(1, first.RunPending());
        Assert.Equal(["first"], ran);
        Assert.Equal(0, second.RenderFrames());
        Assert.Equal(["first", "second"], ran);
        second.AdvanceTime(TimeSpan.Zero);
        Assert.Equal(["first", "second", "second again"], ran);
    }

    [Fact]
    public void Frame_requests_coalesce()
    {
        var (platform, view, _) = Open();
        platform.RenderFrames();
        view.RequestFrame();
        view.RequestFrame();
        view.RequestFrame();
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal(0, platform.RenderFrames());
        Assert.Equal(2, view.FrameCount);
    }

    [Fact]
    public void A_frame_asked_for_at_a_time_comes_once_the_clock_reaches_it_and_the_earliest_time_wins()
    {
        var (platform, view, handler) = Open();
        platform.RenderFrames();
        view.RequestFrameAt(platform.Time + TimeSpan.FromMilliseconds(500));
        view.RequestFrameAt(platform.Time + TimeSpan.FromMilliseconds(300));
        view.RequestFrameAt(platform.Time + TimeSpan.FromMilliseconds(400));
        Assert.Equal(platform.Time + TimeSpan.FromMilliseconds(300), view.FrameDueAt);
        platform.AdvanceTime(TimeSpan.FromMilliseconds(200));
        Assert.Equal(0, platform.RenderFrames());

        // A frame for another reason meanwhile leaves the timed request standing.
        view.RequestFrame();
        Assert.Equal(1, platform.RenderFrames());
        Assert.NotNull(view.FrameDueAt);

        platform.AdvanceTime(TimeSpan.FromMilliseconds(100));
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal(TimeSpan.FromMilliseconds(300), handler.Timings[^1].TargetTime);
        // That frame used the request up; later times asked for were dropped with it.
        Assert.Null(view.FrameDueAt);
        platform.AdvanceTime(TimeSpan.FromSeconds(1));
        Assert.Equal(0, platform.RenderFrames());

        view.RequestFrameAt(platform.Time + TimeSpan.FromSeconds(1));
        view.Dispose();
        Assert.Null(view.FrameDueAt);
    }

    [Fact]
    public void A_frame_requested_while_producing_one_follows_it()
    {
        var (platform, view, handler) = Open();
        var remaining = 3;
        handler.DuringFrame = () =>
        {
            if (--remaining > 0) view.RequestFrame();
        };
        while (platform.RenderFrames() > 0) platform.AdvanceTime(platform.Options.RefreshInterval);
        Assert.Equal(3, view.FrameCount);
        Assert.Equal([TimeSpan.Zero, platform.Options.RefreshInterval, platform.Options.RefreshInterval * 2], handler.Timings.Select(t => t.TargetTime));
    }

    [Fact]
    public void Scenes_alternate_so_none_is_reused_while_it_could_be_in_flight()
    {
        var (platform, view, handler) = Open();
        for (var i = 0; i < 4; i++)
        {
            view.RequestFrame();
            platform.RenderFrames();
        }
        Assert.NotSame(handler.Scenes[0], handler.Scenes[1]);
        Assert.Same(handler.Scenes[0], handler.Scenes[2]);
        Assert.Same(handler.Scenes[1], handler.Scenes[3]);
    }

    [Fact]
    public void Pumping_frames_allocates_nothing_in_the_steady_state()
    {
        var (platform, view, _) = Open();
        var second = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(8, 8) }, new RecordingHandler());
        for (var i = 0; i < 2; i++)
        {
            view.RequestFrame();
            second.RequestFrame();
            platform.RenderFrames();
        }
        // The recording handler keeps a list of every call, so measure only the pump on idle views, after one idle
        // pump has run that path for the first time.
        platform.RenderFrames();
        var produced = -1;
        Assert.Equal(0, Allocations.Measure(() => produced = platform.RenderFrames()));
        Assert.Equal(0, produced);
    }

    [Fact]
    public void Metric_changes_notify_the_handler_and_request_a_frame()
    {
        var (platform, view, handler) = Open();
        platform.RenderFrames();
        view.Resize(new Size(30, 12));
        view.Resize(new Size(30, 12)); // unchanged: no call
        view.SetMetrics(view.Metrics with { Scale = 2 });
        Assert.Equal(["frame", "metrics 30x12@1", "metrics 30x12@2"], handler.Calls);
        Assert.True(view.IsFrameRequested);
        platform.RenderFrames();
        Assert.Equal((60, 24), (view.PixelWidth, view.PixelHeight));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SetMetrics(view.Metrics with { Scale = 0 }));
    }

    [Fact]
    public void Damage_limits_what_is_redrawn()
    {
        var (platform, view, handler) = Open();
        platform.RenderFrames();
        handler.Fill = Colors.Blue;
        handler.Damage = new Rect(2, 2, 3, 3);
        view.RequestFrame();
        platform.RenderFrames();
        Assert.Equal(handler.Damage, view.LastDamage);
        // Inside the damage (padded by a pixel) the new frame shows; elsewhere the previous one remains.
        Assert.Equal(255, PixelAt(view, 3, 3).B);
        Assert.Equal(255, PixelAt(view, 15, 8).R);
    }

    [Fact]
    public void Checking_damage_fails_a_frame_that_changed_outside_the_damage_it_reported()
    {
        var (platform, view, handler) = Open(new HeadlessOptions { CheckDamage = true });
        platform.RenderFrames();
        // Honest damage: everything that changed.
        handler.Fill = Colors.Blue;
        handler.Damage = new Rect(0, 0, view.Metrics.Size.Width, view.Metrics.Size.Height);
        view.RequestFrame();
        platform.RenderFrames();
        // The fill changes everywhere, but only a corner is reported.
        handler.Fill = Colors.Green;
        handler.Damage = new Rect(0, 0, 3, 3);
        view.RequestFrame();
        var error = Assert.Throws<InvalidOperationException>(() => platform.RenderFrames());
        Assert.Contains("device pixel", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Input_sent_as_a_user_gives_it_holds_the_mouse_buttons_pressed_until_released_and_is_stamped_with_the_platforms_time()
    {
        var (platform, view, handler) = Open();
        IViewInput input = view;
        platform.AdvanceTime(TimeSpan.FromSeconds(2));
        input.SendMouse(PointerEventKind.Move, new Point(1, 1), PointerButtons.None, KeyModifiers.None, 0);
        input.SendMouse(PointerEventKind.Down, new Point(1, 1), PointerButtons.Primary, KeyModifiers.Shift, 2);
        input.SendMouse(PointerEventKind.Move, new Point(3, 1), PointerButtons.None, KeyModifiers.None, 0);
        input.SendMouse(PointerEventKind.Down, new Point(3, 1), PointerButtons.Secondary, KeyModifiers.None, 1);
        input.SendMouse(PointerEventKind.Up, new Point(3, 1), PointerButtons.Primary, KeyModifiers.None, 1);
        input.SendMouse(PointerEventKind.Up, new Point(3, 1), PointerButtons.Secondary, KeyModifiers.None, 1);

        Assert.Equal(
            [
                (PointerEventKind.Move, PointerButtons.None, PointerButtons.None, 0),
                (PointerEventKind.Down, PointerButtons.Primary, PointerButtons.Primary, 2),
                (PointerEventKind.Move, PointerButtons.Primary, PointerButtons.None, 0),
                (PointerEventKind.Down, PointerButtons.Primary | PointerButtons.Secondary, PointerButtons.Secondary, 1),
                (PointerEventKind.Up, PointerButtons.Secondary, PointerButtons.Primary, 1),
                (PointerEventKind.Up, PointerButtons.None, PointerButtons.Secondary, 1),
            ],
            handler.Pointers.Select(p => (p.Kind, p.Buttons, p.ChangedButton, p.ClickCount)));
        Assert.All(handler.Pointers, p => Assert.Equal((PointerType.Mouse, TimeSpan.FromSeconds(2)), (p.Type, p.Timestamp)));
        Assert.Equal(KeyModifiers.Shift, handler.Pointers[1].Modifiers);
        Assert.Throws<ArgumentOutOfRangeException>(() => input.SendMouse(PointerEventKind.Cancel, default, PointerButtons.None, KeyModifiers.None, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => input.SendMouse(PointerEventKind.Down, default, PointerButtons.Middle, KeyModifiers.None, 1));

        input.SendScroll(new Point(2, 2), new System.Numerics.Vector2(0, 30), ScrollUnit.Line, KeyModifiers.None);
        Assert.Equal("scroll 30", handler.Calls[^1]);
    }

    [Fact]
    public void Taking_the_keyboard_for_input_gives_the_view_focus_and_keys_need_it()
    {
        var (_, view, handler) = Open();
        IViewInput input = view;
        Assert.Equal(InputFocus.None, input.Focus);
        Assert.Throws<InvalidOperationException>(() => input.SendKey(KeyEventKind.Down, Key.A, KeyModifiers.None));
        Assert.Equal(InputFocus.Platform, input.TakeFocus());
        Assert.Equal(InputFocus.Platform, input.Focus);
        Assert.Equal(["focus True"], handler.Calls.Where(c => c.StartsWith("focus", StringComparison.Ordinal)));
        // Here the platform's focus is the only kind: releasing a hold leaves it.
        input.ReleaseFocus();
        Assert.True(view.IsFocused);
    }

    [Fact]
    public async Task A_capture_draws_the_requested_frame_first_even_while_hidden_and_copies_the_image()
    {
        var (_, view, handler) = Open();
        handler.Fill = Colors.Red;
        view.SetVisible(false);
        var first = await view.CaptureAsync();
        Assert.Equal((20, 10, 1f), (first.PixelWidth, first.PixelHeight, first.Scale));
        Assert.Equal(Bgr(Colors.Red), (first.Pixels[0], first.Pixels[1], first.Pixels[2]));
        Assert.Equal(view.Pixels.ToArray(), first.Pixels);
        Assert.Equal(1, view.FrameCount);

        // Nothing changed: the same frame, not drawn again; something did: drawn first.
        await view.CaptureAsync();
        Assert.Equal(1, view.FrameCount);
        handler.Fill = Colors.Blue;
        view.RequestFrame();
        var second = await view.CaptureAsync();
        Assert.Equal(2, view.FrameCount);
        Assert.Equal(Bgr(Colors.Blue), (second.Pixels[0], second.Pixels[1], second.Pixels[2]));
        // A copy: the earlier capture kept its image.
        Assert.Equal(Bgr(Colors.Red), (first.Pixels[0], first.Pixels[1], first.Pixels[2]));

        static (byte, byte, byte) Bgr(Color c) => ((byte)MathF.Round(c.B * 255), (byte)MathF.Round(c.G * 255), (byte)MathF.Round(c.R * 255));
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => { _ = view.CaptureAsync(); });
    }

    [Fact]
    public void Pointer_events_arrive_in_order()
    {
        var (_, view, handler) = Open();
        PointerEvent Event(PointerEventKind kind, float x) =>
            new(kind, PointerType.Mouse, 1, new Point(x, 5), kind == PointerEventKind.Down ? PointerButtons.Primary : PointerButtons.None,
                PointerButtons.Primary, KeyModifiers.None, 0.5f, TimeSpan.Zero, kind == PointerEventKind.Move ? 0 : 1);
        view.SendPointer(Event(PointerEventKind.Down, 1));
        view.SendPointer(Event(PointerEventKind.Move, 4));
        view.SendPointer(Event(PointerEventKind.Up, 4));
        Assert.Equal([PointerEventKind.Down, PointerEventKind.Move, PointerEventKind.Up], handler.Pointers.Select(p => p.Kind));
        Assert.Equal(new Point(4, 5), handler.Pointers[^1].Position);
        // A press needs a click count, and a move has none.
        Assert.Throws<ArgumentException>(() => view.SendPointer(Event(PointerEventKind.Down, 1) with { ClickCount = 0 }));
        Assert.Throws<ArgumentException>(() => view.SendPointer(Event(PointerEventKind.Move, 1) with { ClickCount = 2 }));
    }

    [Fact]
    public void A_press_the_handler_puts_on_an_overlaid_title_bar_moves_the_window_instead_of_arriving()
    {
        var (platform, standard, standardHandler) = Open();
        var handler = new RecordingHandler { IsTitleBar = p => p.Y < 28 };
        var view = (HeadlessView)platform.CreateView(new ViewOptions { TitleBar = TitleBarStyle.Overlay, Size = new Size(100, 100) }, handler);
        PointerEvent Event(PointerEventKind kind, float y, PointerButtons changed = PointerButtons.Primary, int clicks = 1) =>
            new(kind, PointerType.Mouse, 1, new Point(50, y), kind == PointerEventKind.Down ? changed : PointerButtons.None,
                kind == PointerEventKind.Move ? PointerButtons.None : changed, KeyModifiers.None, 0.5f, TimeSpan.Zero,
                kind == PointerEventKind.Move ? 0 : clicks);

        // On the title bar: asked once, and neither the press, the moves while it is held nor the release arrive.
        view.SendPointer(Event(PointerEventKind.Down, 10));
        view.SendPointer(Event(PointerEventKind.Move, 60));
        view.SendPointer(Event(PointerEventKind.Up, 60));
        Assert.Equal(["hit test 50,10"], handler.Calls);
        Assert.Equal(1, view.TitleBarPresses);
        // A double click on it is the title bar's too.
        view.SendPointer(Event(PointerEventKind.Down, 10, clicks: 2));
        view.SendPointer(Event(PointerEventKind.Up, 10, clicks: 2));
        Assert.Equal(2, view.TitleBarPresses);

        // Below it, and with other buttons, presses arrive as ever.
        handler.Calls.Clear();
        view.SendPointer(Event(PointerEventKind.Down, 50));
        view.SendPointer(Event(PointerEventKind.Up, 50));
        view.SendPointer(Event(PointerEventKind.Down, 10, PointerButtons.Secondary));
        view.SendPointer(Event(PointerEventKind.Move, 12));
        view.SendPointer(Event(PointerEventKind.Up, 10, PointerButtons.Secondary));
        Assert.Equal(["hit test 50,50", "pointer Down", "pointer Up", "pointer Down", "pointer Move", "pointer Up"], handler.Calls);
        Assert.Equal(2, view.TitleBarPresses);

        // A window with the standard title bar is never asked.
        standardHandler.IsTitleBar = _ => true;
        standardHandler.Calls.Clear();
        standard.SendPointer(Event(PointerEventKind.Down, 10));
        Assert.Equal(["pointer Down"], standardHandler.Calls);
        Assert.Equal(0, standard.TitleBarPresses);
    }

    [Fact]
    public void Keys_reach_only_a_focused_view_and_report_whether_they_were_used()
    {
        var (_, view, handler) = Open();
        Assert.False(view.IsFocused);
        Assert.Throws<InvalidOperationException>(() => view.SendKey(default));
        view.SetFocus(true);
        Assert.True(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.Q, Key.A, KeyModifiers.Meta, false, TimeSpan.Zero)));
        Assert.False(view.SendKey(new KeyEvent(KeyEventKind.Up, Key.Unidentified, Key.Digit2, KeyModifiers.None, false, TimeSpan.Zero)));
        view.SetFocus(false);
        view.SetFocus(false);
        Assert.Throws<InvalidOperationException>(() => view.SendKey(default));
        view.SetFocus(true);
        view.SendScroll(new ScrollEvent(new Point(1, 1), new System.Numerics.Vector2(0, 3), ScrollUnit.Line, GesturePhase.None, false, KeyModifiers.None, TimeSpan.Zero));
        view.SendGesture(new GestureEvent(GestureKind.Magnify, new Point(1, 1), 0.1f, GesturePhase.Began, KeyModifiers.None, TimeSpan.Zero));
        Assert.Equal(["focus True", "key Down Q", "key Up Unidentified", "focus False", "focus True", "scroll 3", "gesture Magnify"], handler.Calls);
    }

    [Fact]
    public void A_hidden_view_produces_no_frames_and_shows_the_one_requested_meanwhile_once_visible()
    {
        var (platform, view, handler) = Open();
        Assert.True(view.IsVisible);
        Assert.Equal(1, platform.RenderFrames());
        view.SetVisible(false);
        view.SetVisible(false);
        view.RequestFrame();
        Assert.Equal(0, platform.RenderFrames());
        Assert.True(view.IsFrameRequested);
        view.SetVisible(true);
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal(0, platform.RenderFrames());
        Assert.Equal(["frame", "visible False", "visible True", "frame"], handler.Calls);
    }

    [Fact]
    public void Statistics_report_the_caches_of_every_renderer_that_draws_the_frames()
    {
        // The view's renderer, the one its damage check draws each frame with in full, and the one its scene check draws
        // the scenes with again: each keeps the path's mask from the second time it draws it, on its atlas's first page.
        var (platform, view, handler) = Open(new HeadlessOptions { CheckDamage = true, CheckSceneLifetime = true });
        handler.Shape = Cis.Graphics.Path.Parse("M2 2 L18 2 L10 9 Z");
        platform.RenderFrames();
        Assert.Equal(0, view.Statistics.Caches.Masks.Managed);
        for (var i = 0; i < 2; i++)
        {
            view.RequestFrame();
            platform.RenderFrames();
        }

        // Nothing else is cached; the limits are three renderers'.
        var none = new SoftwareRenderer().Caches;
        var three = none + none + none;
        var caches = view.Statistics.Caches;
        Assert.Equal(three with { Masks = three.Masks with { Managed = 3 * new MaskAtlas().PageBytes } }, caches);
        Assert.Equal((3 * new MaskAtlas().PageBytes, 0), (caches.Managed, caches.Gpu));
        Assert.True(caches.IsWithinLimits);
    }

    [Fact]
    public async Task Statistics_count_frames_and_the_clipboard_keeps_text()
    {
        var (platform, view, _) = Open();
        platform.RenderFrames();
        view.RequestFrame();
        platform.RenderFrames();
        Assert.Equal(new ViewStatistics(2, 2, 0, 0, "Software", 0, new SoftwareRenderer().Caches), view.Statistics);

        var clipboard = ((IPlatform)platform).Clipboard;
        Assert.Null(await clipboard.GetTextAsync());
        clipboard.SetText("héllo");
        Assert.Equal("héllo", await clipboard.GetTextAsync());
    }

    [Fact]
    public async Task The_clipboard_holds_one_copy_of_text_an_image_and_files_and_another_app_may_offer_any_kind()
    {
        var platform = new HeadlessPlatform();
        var clipboard = platform.Clipboard;
        var picture = Bitmap.FromStraightRgba(1, 1, [10, 20, 30, 255]);
        var shared = ((IPlatform)platform).Clipboard;
        Assert.Equal(ClipboardFormats.None, shared.Formats);
        Assert.Null(await shared.GetImageAsync());
        Assert.Empty(await shared.GetFilesAsync());

        shared.Set(new ClipboardContent { Text = "A picture", Image = picture, Files = [TestPaths.Rooted("/tmp/a.epub"), TestPaths.Rooted("/tmp/b.epub")] });
        Assert.Equal(ClipboardFormats.Text | ClipboardFormats.Image | ClipboardFormats.Files, shared.Formats);
        Assert.Equal("A picture", await shared.GetTextAsync());
        Assert.Same(picture, await shared.GetImageAsync());
        Assert.Equal([TestPaths.Rooted("/tmp/a.epub"), TestPaths.Rooted("/tmp/b.epub")], (await shared.GetFilesAsync()).Select(file => file.Path));

        // A copy replaces all of the last one; one that can't be put leaves it.
        shared.SetText("words");
        Assert.Equal(ClipboardFormats.Text, shared.Formats);
        Assert.Null(clipboard.Image);
        Assert.Empty(clipboard.Files);
        Assert.Throws<ArgumentException>(() => shared.Set(new ClipboardContent()));
        Assert.Throws<ArgumentException>(() => shared.Set(new ClipboardContent { Files = ["a.epub"] }));
        Assert.Equal("words", await shared.GetTextAsync());

        // Another app, as a test stands in for it, offers a kind of its own.
        clipboard.Text = null;
        clipboard.Files = [TestPaths.Rooted("/tmp/c.epub")];
        Assert.Equal(ClipboardFormats.Files, shared.Formats);
        Assert.Equal([TestPaths.Rooted("/tmp/c.epub")], (await shared.GetFilesAsync()).Select(file => file.Path));
    }

    [Fact]
    public async Task A_primary_selection_is_there_only_when_asked_for_and_apart_from_the_clipboard()
    {
        // As on macOS and Windows, there is none unless the options give one (a Linux desktop's).
        Assert.Null(((IPlatform)new HeadlessPlatform()).PrimarySelection);

        var platform = new HeadlessPlatform(new HeadlessOptions { HasPrimarySelection = true });
        var primary = ((IPlatform)platform).PrimarySelection;
        Assert.NotNull(primary);
        Assert.Same(platform.PrimarySelection, primary);
        Assert.NotSame(((IPlatform)platform).Clipboard, primary);
        Assert.Null(await primary.GetTextAsync());

        // What is selected is not what is copied: each holds its own.
        primary.SetText("selected");
        ((IPlatform)platform).Clipboard.SetText("copied");
        Assert.Equal("selected", await primary.GetTextAsync());
        Assert.Equal("copied", platform.Clipboard.Text);
        // Another app selecting something puts it there.
        platform.PrimarySelection!.Text = "theirs";
        Assert.Equal("theirs", await primary.GetTextAsync());
    }

    [Fact]
    public async Task The_clipboard_holds_html_rtf_a_link_and_the_apps_own_kinds_beside_text()
    {
        var platform = new HeadlessPlatform();
        var shared = ((IPlatform)platform).Clipboard;
        byte[] note = [1, 2, 3];
        shared.Set(new ClipboardContent
        {
            Text = "Milk",
            Html = "<b>Milk</b>",
            Rtf = @"{\rtf1 Milk}",
            Url = new Uri("https://example.com/milk"),
            Data = new Dictionary<string, byte[]> { ["com.example.todo.reminder"] = note },
        });
        Assert.Equal(ClipboardFormats.Text | ClipboardFormats.Html | ClipboardFormats.Rtf | ClipboardFormats.Url, shared.Formats);
        Assert.Equal("<b>Milk</b>", await shared.GetHtmlAsync());
        Assert.Equal(@"{\rtf1 Milk}", await shared.GetRtfAsync());
        Assert.Equal(new Uri("https://example.com/milk"), await shared.GetUrlAsync());
        Assert.True(shared.HasData("com.example.todo.reminder"));
        Assert.False(shared.HasData("com.example.todo.list"));
        Assert.Equal(note, await shared.GetDataAsync("com.example.todo.reminder"));
        Assert.Null(await shared.GetDataAsync("com.example.todo.list"));

        // The clipboard keeps its own copy: changing the bytes given doesn't change what was copied.
        note[0] = 9;
        Assert.Equal([1, 2, 3], await shared.GetDataAsync("com.example.todo.reminder"));

        // Kinds the system names, links to files and relative links aren't the app's own data or a link to share.
        Assert.Throws<ArgumentException>(() => shared.HasData("public.html"));
        Assert.Throws<ArgumentException>(() => shared.HasData("reminder"));
        Assert.Throws<ArgumentException>(() => shared.Set(new ClipboardContent { Data = new Dictionary<string, byte[]> { ["com.apple.note"] = [1] } }));
        // Nor is no bytes: Windows' clipboard takes no empty block.
        Assert.Throws<ArgumentException>(() => shared.Set(new ClipboardContent { Data = new Dictionary<string, byte[]> { ["com.example.todo.reminder"] = [] } }));
        Assert.Throws<ArgumentException>(() => shared.Set(new ClipboardContent { Url = new Uri("file:///tmp/a.epub") }));
        Assert.Throws<ArgumentException>(() => shared.Set(new ClipboardContent { Url = new Uri("milk", UriKind.Relative) }));
        Assert.Equal("Milk", await shared.GetTextAsync());

        shared.Set(new ClipboardContent { Data = new Dictionary<string, byte[]> { ["com.example.todo.reminder"] = [4] } });
        Assert.Equal(ClipboardFormats.None, shared.Formats);
        Assert.Null(await shared.GetHtmlAsync());
        Assert.True(shared.HasData("com.example.todo.reminder"));
    }

    [Fact]
    public void Fonts_are_the_ones_the_options_list_and_families_match_without_case()
    {
        Assert.Empty(new HeadlessPlatform().Fonts.GetFonts());
        Assert.Null(new HeadlessPlatform().Fonts.GetInterfaceFont());

        var regular = new SystemFont("/fonts/Sans.ttc", "Sans-Regular", "Sans");
        var bold = new SystemFont("/fonts/Sans.ttc", "Sans-Bold", "Sans", [new FontVariation("wght", 700)]);
        var serif = new SystemFont("/fonts/Serif.ttf", "Serif", "Serif", isImmutable: true);
        var listed = new List<SystemFont> { regular, bold, serif };
        var fallback = new List<SystemFont> { serif, bold };
        var fonts = new HeadlessPlatform(new HeadlessOptions { Fonts = listed, InterfaceFont = regular, FallbackFonts = fallback }).Fonts;
        listed.Clear(); // the platform keeps its own snapshot
        fallback.Clear();

        Assert.Equal([regular, bold, serif], fonts.GetFonts());
        Assert.Equal([regular, bold], fonts.GetFamily("sANS"));
        Assert.Empty(fonts.GetFamily("Sans Serif"));
        Assert.Same(regular, fonts.GetInterfaceFont());
        Assert.Equal([serif, bold], fonts.GetFallbackFonts(regular, "ja"));
        Assert.Empty(new HeadlessPlatform().Fonts.GetFallbackFonts(regular, ""));
        Assert.Equal([new FontVariation("wght", 700)], bold.Variations);
        Assert.Empty(regular.Variations);
        Assert.True(serif.IsImmutable);
        Assert.False(regular.IsImmutable);
    }

    [Fact]
    public void A_handler_can_refuse_to_close_and_nothing_follows_OnClosed()
    {
        var (platform, view, handler) = Open();
        handler.AllowClose = false;
        Assert.False(view.RequestClose());
        Assert.False(view.IsClosed);

        handler.AllowClose = true;
        view.RequestFrame();
        Assert.True(view.RequestClose());
        Assert.True(view.IsClosed);
        Assert.Empty(platform.Views);

        // Nothing reaches the handler after OnClosed.
        view.RequestFrame();
        Assert.False(view.RenderFrame());
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => view.SendPointer(default));
        Assert.Throws<ObjectDisposedException>(() => view.Resize(new Size(5, 5)));
        Assert.Equal(["close requested", "close requested", "closed"], handler.Calls);
        Assert.Equal(0, view.Pixels.Length);
    }

    [Fact]
    public void A_handler_closing_its_view_while_producing_a_frame_gets_no_further_calls()
    {
        var (platform, view, handler) = Open();
        handler.DuringFrame = view.Dispose;
        Assert.Equal(0, platform.RenderFrames());
        Assert.Equal(["frame", "closed"], handler.Calls);
        Assert.Equal(0, view.FrameCount);
    }

    [Fact]
    public void A_window_records_whether_it_stays_on_top()
    {
        var (_, view, _) = Open();
        Assert.False(view.IsTopmost);
        Assert.True(view.TrySetTopmost(true));
        Assert.True(view.IsTopmost);
        Assert.True(view.TrySetTopmost(false));
        Assert.False(view.IsTopmost);
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => view.TrySetTopmost(true));
    }

    [Fact]
    public void A_window_keeps_to_its_minimum_size_whoever_resizes_it()
    {
        var platform = new HeadlessPlatform();
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(300, 500), MinSize = new Size(400, 0) }, handler);
        Assert.Equal(new Size(400, 500), view.Metrics.Size);
        Assert.Equal(new Size(400, 0), view.MinSize);

        // The user's resizing and the app's both stop at it.
        view.Resize(new Size(100, 100));
        Assert.Equal(new Size(400, 100), view.Metrics.Size);
        Assert.True(view.TryResize(new Size(350, 80)));
        Assert.Equal(new Size(400, 80), view.Metrics.Size);

        // A larger minimum grows the window at once and tells the handler; a smaller one leaves it be.
        handler.Calls.Clear();
        Assert.True(view.TrySetMinSize(new Size(450, 200)));
        Assert.Equal(new Size(450, 200), view.Metrics.Size);
        Assert.Equal(["metrics 450x200@1"], handler.Calls);
        Assert.True(view.TrySetMinSize(Size.Zero));
        Assert.Equal(new Size(450, 200), view.Metrics.Size);
        view.Resize(new Size(10, 10));
        Assert.Equal(new Size(10, 10), view.Metrics.Size);

        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetMinSize(new Size(-1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetMinSize(new Size(float.NaN, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetMinSize(new Size(0, float.PositiveInfinity)));
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => view.TrySetMinSize(Size.Zero));
    }

    [Fact]
    public void A_window_opens_centered_or_where_it_was_kept_and_tells_where_it_goes()
    {
        var platform = new HeadlessPlatform();
        WindowPlacement? Opened(WindowPlacement? placement) =>
            platform.CreateView(new ViewOptions { Size = new Size(800, 600), MinSize = new Size(300, 0), Placement = placement }, new RecordingHandler()).Placement;

        // On the main screen, 1440×900 unless set: centered, or where it was kept, at the size kept (to the minimum).
        Assert.Equal(new WindowPlacement(new Rect(320, 150, 800, 600), false), Opened(null));
        Assert.Equal(new WindowPlacement(new Rect(100, 50, 500, 400), false), Opened(new WindowPlacement(new Rect(100, 50, 500, 400), false)));
        Assert.Equal(new WindowPlacement(new Rect(-200, 870, 300, 100), false), Opened(new WindowPlacement(new Rect(-200, 870, 200, 100), false)));
        // Kept on a display since unplugged, or with too little of its top on this one to get hold of: centered instead.
        Assert.Equal(new WindowPlacement(new Rect(470, 250, 500, 400), false), Opened(new WindowPlacement(new Rect(2000, 100, 500, 400), false)));
        Assert.Equal(new WindowPlacement(new Rect(470, 250, 500, 400), false), Opened(new WindowPlacement(new Rect(-450, 100, 500, 400), false)));
        Assert.Equal(new WindowPlacement(new Rect(470, 250, 500, 400), false), Opened(new WindowPlacement(new Rect(100, -30, 500, 400), false)));

        // Moved by the user or the app, and resized, it tells its handler where it is now.
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(800, 600) }, handler);
        view.Move(new Point(10, 20));
        Assert.True(view.TryMove(new Point(30, 40)));
        view.Move(new Point(30, 40));
        view.Resize(new Size(640, 480));
        Assert.Equal([new(new Rect(10, 20, 800, 600), false), new(new Rect(30, 40, 800, 600), false), new(new Rect(30, 40, 640, 480), false)], handler.Placements);
        Assert.Equal(new WindowPlacement(new Rect(30, 40, 640, 480), false), view.Placement);
        view.Dispose();
        Assert.Throws<ObjectDisposedException>(() => view.TryMove(Point.Zero));
    }

    [Fact]
    public void Full_screen_comes_after_the_request_fills_the_screen_and_goes_back_where_the_window_was()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { MainScreen = new Rect(0, 0, 1000, 700) });
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(400, 300), TitleBar = TitleBarStyle.Overlay }, handler);
        var bounds = view.Placement!.Value.Bounds;
        Assert.Equal(28, view.Metrics.SafeArea.Top);

        Assert.True(view.TrySetFullScreen(true));
        // Never before the request returns: the transition is posted, as a real one comes after an animation.
        Assert.False(view.Placement!.Value.IsFullScreen);
        Assert.False(view.TryMove(Point.Zero));
        Assert.False(view.TryResize(new Size(100, 100)));
        handler.Calls.Clear();
        platform.RunPending();
        Assert.Equal(new WindowPlacement(bounds, true), view.Placement);
        Assert.Equal(new Size(1000, 700), view.Metrics.Size);
        // The overlaid title bar's strip goes with the title bar.
        Assert.Equal(0, view.Metrics.SafeArea.Top);
        Assert.Equal(["metrics 1000x700@1"], handler.Calls);
        Assert.Equal(new WindowPlacement(bounds, true), handler.Placements[^1]);
        Assert.False(view.TryMove(Point.Zero));
        Assert.Throws<InvalidOperationException>(() => view.Move(Point.Zero));

        // Back where it was; asked twice meanwhile, the last request is the one kept.
        Assert.True(view.TrySetFullScreen(false));
        Assert.True(view.TrySetFullScreen(true));
        Assert.True(view.TrySetFullScreen(false));
        platform.RunPending();
        Assert.Equal(new WindowPlacement(bounds, false), view.Placement);
        Assert.Equal(new Size(400, 300), view.Metrics.Size);
        Assert.Equal(28, view.Metrics.SafeArea.Top);
        Assert.True(view.TryMove(Point.Zero));

        // Asked for and taken back before the transition: nothing happens.
        var told = handler.Placements.Count;
        view.TrySetFullScreen(true);
        view.TrySetFullScreen(false);
        platform.RunPending();
        Assert.False(view.Placement!.Value.IsFullScreen);
        Assert.Equal(told, handler.Placements.Count);

        // Kept in full screen, a window opens where it goes back to and goes into full screen after.
        var kept = new WindowPlacement(new Rect(50, 60, 300, 200), true);
        var again = (HeadlessView)platform.CreateView(new ViewOptions { Placement = kept }, new RecordingHandler());
        Assert.Equal(kept with { IsFullScreen = false }, again.Placement);
        platform.RunPending();
        Assert.Equal(kept, again.Placement);
        Assert.Equal(new Size(1000, 700), again.Metrics.Size);
    }

    [Fact]
    public void A_single_view_platform_fills_the_screen_with_one_view()
    {
        var options = new HeadlessOptions { SupportsMultipleViews = false, ScreenSize = new Size(40, 80), Scale = 3, SafeArea = new Thickness(0, 10, 0, 5) };
        var (platform, view, _) = Open(options, new Size(800, 600));
        Assert.Equal(new ViewMetrics(new Size(40, 80), 3, new Thickness(0, 10, 0, 5), default), view.Metrics);
        Assert.False(view.TryResize(new Size(10, 10)));
        Assert.False(view.TrySetTopmost(true));
        Assert.False(view.IsTopmost);
        Assert.False(view.TrySetMinSize(new Size(100, 100)));
        Assert.Equal(new Size(40, 80), view.Metrics.Size);
        Assert.Null(view.Placement);
        Assert.False(view.TryMove(Point.Zero));
        Assert.False(view.TrySetFullScreen(true));
        Assert.Throws<NotSupportedException>(() => view.Move(Point.Zero));
        Assert.Throws<NotSupportedException>(() => platform.CreateView(new ViewOptions(), new RecordingHandler()));
        view.Dispose();
        Assert.NotNull(platform.CreateView(new ViewOptions(), new RecordingHandler()));
    }

    [Fact]
    public void Desktop_platforms_render_every_view_that_asked()
    {
        var (platform, first, _) = Open();
        var second = (HeadlessView)platform.CreateView(new ViewOptions { Title = "second", Size = new Size(8, 8) }, new RecordingHandler());
        Assert.Equal(2, platform.RenderFrames());
        second.RequestFrame();
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal((1, 2), (first.FrameCount, second.FrameCount));
        Assert.Equal(["test", "second"], platform.Views.Select(v => ((HeadlessView)v).Title));
    }

    [Fact]
    public void The_application_lifecycle_is_forwarded_and_suspension_pauses_frames()
    {
        var app = new RecordingApplication();
        var platform = new HeadlessPlatform();
        Assert.Throws<InvalidOperationException>(platform.Suspend);
        Assert.False(platform.IsSuspended);
        platform.Launch(app);
        Assert.Throws<InvalidOperationException>(() => platform.Launch(app));
        var view = (HeadlessView)platform.Views.Single();

        platform.Suspend();
        Assert.Equal(0, platform.RenderFrames());
        Assert.True(view.IsFrameRequested); // kept for when the app returns
        platform.Resume();
        Assert.Equal(1, platform.RenderFrames());
        platform.SimulateLowMemory();
        Assert.Equal(["launched", "suspended", "resumed", "low memory"], app.Calls);
    }

    [Fact]
    public void Exiting_asks_every_view_then_closes_them_and_tells_the_application_once()
    {
        var app = new RecordingApplication { ViewCount = 2 };
        var platform = new HeadlessPlatform();
        Assert.Throws<InvalidOperationException>(() => platform.Exit());
        platform.Launch(app);
        var (first, second) = (app.Handlers[0], app.Handlers[1]);

        // One view refusing leaves them all open, the app running.
        second.AllowClose = false;
        Assert.False(platform.Exit());
        Assert.False(platform.HasExited);
        Assert.Equal(2, platform.Views.Count);
        Assert.Equal(["close requested"], first.Calls);
        Assert.Equal(["close requested"], second.Calls);

        second.AllowClose = true;
        platform.Dispatcher.Post(() => app.Calls.Add("posted before exiting"));
        Assert.True(platform.Exit());
        Assert.True(platform.HasExited);
        Assert.Empty(platform.Views);
        Assert.Equal(["close requested", "close requested", "closed"], first.Calls);
        Assert.Equal(["close requested", "close requested", "closed"], second.Calls);
        Assert.Equal(["launched", "exiting"], app.Calls);

        // Ended for good: posted work doesn't run, no view opens, and it isn't told again.
        Assert.Equal(0, platform.RunPending());
        Assert.True(platform.Exit());
        Assert.Equal(["launched", "exiting"], app.Calls);
        Assert.Throws<InvalidOperationException>(() => platform.CreateView(new ViewOptions { Size = new Size(4, 4) }, new RecordingHandler()));
    }

    private sealed class RecordingApplication : IApplication
    {
        public List<string> Calls { get; } = [];

        public int ViewCount { get; init; } = 1;

        public List<RecordingHandler> Handlers { get; } = [];

        public void OnLaunched(IPlatform platform)
        {
            Calls.Add("launched");
            for (var i = 0; i < ViewCount; i++)
            {
                var handler = new RecordingHandler();
                Handlers.Add(handler);
                platform.CreateView(new ViewOptions { Size = new Size(4, 4) }, handler);
            }
        }

        public void OnSuspended() => Calls.Add("suspended");
        public void OnResumed() => Calls.Add("resumed");
        public void OnLowMemory() => Calls.Add("low memory");
        public void OnExiting() => Calls.Add("exiting");
        public void OnUnhandledException(Exception exception) => Calls.Add("unhandled exception");

        public void OnNotificationResponse(NotificationResponse response) => Calls.Add($"notification {response.NotificationId} {response.ActionId}{(response.Text is null ? "" : $" \"{response.Text}\"")}");

        public void OnNotificationDismissed(string notificationId) => Calls.Add($"dismissed {notificationId}");

        public void OnOpenFiles(IReadOnlyList<PickedFile> files) => Calls.Add($"open {string.Join(", ", files)}");

        public void OnOpenUrls(IReadOnlyList<Uri> urls) => Calls.Add($"open links {string.Join(", ", urls)}");

        public void OnSecondInstance(SecondInstance instance) =>
            Calls.Add($"second instance {string.Join(" ", instance.Arguments)} in {instance.WorkingDirectory}");

        public void OnSystemEvent(SystemEvent e) => Calls.Add($"system {e}");
    }
}
