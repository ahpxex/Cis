using System.Runtime.CompilerServices;
using Cis.Graphics;
using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A window's life: shown and hidden, asked to close, closed; and the frames it asks for.</summary>
public class WindowTests
{
    /// <summary>What reads the window's app isn't built again as the window closes: what it would be built into is gone.</summary>
    [Fact]
    public void Content_that_reads_the_app_isnt_built_again_as_the_window_closes()
    {
        var built = new List<bool>();
        var app = new Application(() => Window("Closing", content: () => StackPanel(content: () =>
        {
            var window = UseWindow();
            Switch(() => window.Application is not null, has =>
            {
                built.Add(has);
                Label(has ? "In an app" : "Not yet");
            });
        })));
        using var ui = AppSession.Launch(app, new AppSessionOptions { Platform = TestSystemFonts.With(new HeadlessOptions()) });
        Assert.True(built[^1]);
        var before = built.Count;
        app.Windows[0].Close();
        Assert.Equal(before, built.Count);
    }

    [Fact]
    public void Hiding_and_showing_the_view_is_told_once_each_and_frames_wait_until_it_shows()
    {
        var box = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(box);
        ui.Frames();
        var told = new List<bool>();
        ui.Window.ShownChanged += told.Add;

        ui.View.SetVisible(false);
        Assert.False(ui.Window.IsShown);
        box.Fill = Colors.Blue;
        Assert.Equal(0, ui.Frames());
        ui.View.SetVisible(true);
        Assert.True(ui.Window.IsShown);
        Assert.Equal(1, ui.Frames());
        Assert.Equal([false, true], told);
    }

    [Fact]
    public void Staying_on_top_is_given_to_the_platform_on_opening_and_whenever_it_changes()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        Assert.False(ui.View.IsTopmost);
        ui.Window.IsTopmost = true;
        Assert.True(ui.View.IsTopmost);
        ui.Window.IsTopmost = false;
        Assert.False(ui.View.IsTopmost);

        // Set before the window opens, it applies to the view the window opens in.
        var window = new Window { IsTopmost = true };
        window.Open(ui.Platform, ui.Fonts);
        Assert.True(ui.Platform.Views[^1].IsTopmost);
        window.Close();
    }

    [Fact]
    public void The_minimum_size_is_given_to_the_platform_on_opening_and_whenever_it_changes()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        ui.Window.MinSize = new Size(900, 700);
        Assert.Equal(new Size(900, 700), ui.View.MinSize);
        Assert.Equal(new Size(900, 700), ui.View.Metrics.Size);
        ui.View.Resize(new Size(200, 200));
        Assert.Equal(new Size(900, 700), ui.View.Metrics.Size);
        Assert.Throws<ArgumentOutOfRangeException>(() => ui.Window.MinSize = new Size(-5, 0));

        // Set before the window opens, the window opens at least that large; fitted to its content, it stops there too.
        var window = new Window { MinSize = new Size(120, 90), SizeToContent = SizeToContent.WidthAndHeight, Content = new TestBox(10, 10, Colors.Red) };
        window.Open(ui.Platform, ui.Fonts);
        var view = ui.Platform.Views[^1];
        Assert.Equal(new Size(120, 90), view.MinSize);
        Assert.Equal(new Size(120, 90), view.Metrics.Size);
        window.Close();
    }

    [Fact]
    public void The_maximum_size_and_what_the_user_may_do_are_given_to_the_platform_on_opening_and_whenever_they_change()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        ui.Window.MaxSize = new Size(100, 80);
        Assert.Equal(new Size(100, 80), ui.View.MaxSize);
        Assert.Equal(new Size(100, 80), ui.View.Metrics.Size);
        Assert.Throws<ArgumentOutOfRangeException>(() => ui.Window.MaxSize = new Size(float.NaN, 0));
        ui.Window.Abilities = WindowAbilities.Minimize;
        Assert.Equal(WindowAbilities.Minimize, ui.View.Abilities);

        // Set before the window opens, the window opens so; fitted to its content, it stops at the maximum too.
        var window = new Window
        {
            MaxSize = new Size(60, 40),
            Abilities = WindowAbilities.Close,
            SizeToContent = SizeToContent.WidthAndHeight,
            Content = new TestBox(100, 100, Colors.Red),
            RepresentedFile = TestPaths.Rooted("/tmp/kept.txt"),
            IsDocumentEdited = true,
            TabGroup = "notes",
            OpensAsTab = true,
        };
        window.Open(ui.Platform, ui.Fonts);
        var view = ui.Platform.Views[^1];
        Assert.Equal(new Size(60, 40), view.Metrics.Size);
        Assert.Equal(WindowAbilities.Close, view.Abilities);
        Assert.Equal(TestPaths.Rooted("/tmp/kept.txt"), view.RepresentedFile);
        Assert.True(view.IsDocumentEdited);
        Assert.Equal("notes", view.TabGroup);
        Assert.True(view.OpensAsTab);
        window.RepresentedFile = null;
        window.IsDocumentEdited = false;
        Assert.Null(view.RepresentedFile);
        Assert.False(view.IsDocumentEdited);
        Assert.Throws<ArgumentException>(() => window.RepresentedFile = "relative.txt");
        Assert.False(window.AddTab(ui.Window));
        window.Close();
        Assert.Throws<InvalidOperationException>(() => ui.Window.AddTab(window));
    }

    [Fact]
    public void Minimizing_maximizing_hiding_and_activating_follow_the_window()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        var seen = new List<(bool Minimized, bool Maximized)>();
        using var effect = new Effect(() => seen.Add((ui.Window.IsMinimized, ui.Window.IsMaximized)));
        Assert.True(ui.Window.Maximize());
        Assert.True(ui.Window.Minimize());
        Assert.True(ui.Window.Restore());
        Assert.True(ui.Window.IsMaximized);
        Assert.True(ui.Window.Restore());
        Assert.Equal([(false, false), (false, true), (true, true), (false, true), (false, false)], seen);

        ui.Window.IsHidden = true;
        Assert.True(ui.View.IsHidden);
        ui.Window.Activate();
        Assert.False(ui.Window.IsHidden);
        Assert.False(ui.View.IsHidden);
        Assert.True(ui.View.IsFocused);

        // Opened hidden, it shows once the app says so.
        var window = new Window { IsHidden = true, Content = new TestBox(10, 10, Colors.Red) };
        Assert.Throws<InvalidOperationException>(() => window.Activate());
        Assert.Throws<InvalidOperationException>(() => window.Minimize());
        window.Open(ui.Platform, ui.Fonts);
        var view = ui.Platform.Views[^1];
        Assert.True(view.IsHidden);
        window.IsHidden = false;
        Assert.False(view.IsHidden);
        window.Close();
    }

    [Fact]
    public void The_placement_follows_the_window_and_a_kept_one_opens_it_where_it_was()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        var seen = new List<WindowPlacement?>();
        using var effect = new Effect(() => seen.Add(ui.Window.Placement));
        var start = ui.View.Placement;
        Assert.NotNull(start);
        Assert.Equal(start, ui.Window.Placement);

        Assert.True(ui.Window.Move(new Point(12, 34)));
        ui.View.Resize(new Size(300, 200));
        ui.Window.SetFullScreen(true);
        Assert.False(ui.Window.IsFullScreen);
        ui.Frames();
        Assert.True(ui.Window.IsFullScreen);
        var kept = new WindowPlacement(new Rect(12, 34, 300, 200), true);
        Assert.Equal(kept, ui.Window.Placement);
        Assert.Equal([start, new WindowPlacement(new Rect(new Point(12, 34), start.Value.Bounds.Size), false), new WindowPlacement(new Rect(12, 34, 300, 200), false), kept], seen);

        // Kept, it opens there at its size (not fitted to its content) and goes into full screen; closed, it keeps the last.
        var window = new Window { InitialPlacement = kept, SizeToContent = SizeToContent.WidthAndHeight, Content = new TestBox(10, 10, Colors.Red) };
        Assert.Throws<InvalidOperationException>(() => window.Move(Point.Zero));
        window.Open(ui.Platform, ui.Fonts);
        Assert.Equal(kept with { IsFullScreen = false }, window.Placement);
        ui.Platform.RunPending();
        Assert.Equal(kept, window.Placement);
        window.SetFullScreen(false);
        ui.Platform.RunPending();
        window.Close();
        Assert.Equal(kept with { IsFullScreen = false }, window.Placement);

        // Asked for before it opens without a placement, full screen comes once it opened.
        var full = new Window();
        full.SetFullScreen(true);
        full.Open(ui.Platform, ui.Fonts);
        Assert.False(full.IsFullScreen);
        ui.Platform.RunPending();
        Assert.True(full.IsFullScreen);
        full.Close();
    }

    [Fact]
    public void A_close_request_can_be_refused_and_closing_disposes_the_content_and_is_told()
    {
        var box = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(box);
        ui.Frames();
        var refuse = true;
        var closed = 0;
        ui.Window.Closing += request => request.Cancel = refuse;
        ui.Window.Closed += () => closed++;

        Assert.False(ui.View.RequestClose());
        Assert.True(ui.Window.IsOpen);
        Assert.False(box.IsDisposed);

        refuse = false;
        Assert.True(ui.View.RequestClose());
        Assert.False(ui.Window.IsOpen);
        Assert.True(box.IsDisposed);
        Assert.Null(ui.Window.Content);
        Assert.Equal(1, closed);
    }

    /// <summary>
    /// A window keeps the elements its last frame drew, to compare with the next frame; once it closes there is no next
    /// frame, so it lets them go: a closed window that is still referenced keeps none of its content alive.
    /// </summary>
    [Fact]
    public void A_closed_window_keeps_nothing_its_last_frame_drew_alive()
    {
        using var ui = new UIHarness();
        var drawn = DrawAndClose(ui);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(drawn.TryGetTarget(out _), "The closed window keeps its content alive");
        GC.KeepAlive(ui.Window);
    }

    [Fact]
    public void A_window_a_click_closes_keeps_nothing_alive_that_was_under_the_pointer()
    {
        using var ui = new UIHarness();
        var clicked = ClickToClose(ui);
        Assert.True(ui.View.IsClosed);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(clicked.TryGetTarget(out _), "The window a click closed keeps the button clicked alive");
        GC.KeepAlive(ui.Window);
    }

    [Fact]
    public void Content_disposed_or_taken_elsewhere_as_the_old_content_leaves_leaves_the_window_with_none()
    {
        using var ui = new UIHarness();
        var next = new Box();
        var leaving = new LeavingElement { Left = next.Dispose };
        ui.Window.Content = leaving;
        ui.Frames();
        ui.Window.Content = next;
        Assert.Null(ui.Window.Content);
        Assert.Null(next.Window);
        ui.Frames();

        var elsewhere = new Box();
        var holder = new StackPanel();
        ui.Window.Content = new LeavingElement { Left = () => holder.Add(elsewhere) };
        ui.Frames();
        ui.Window.Content = elsewhere;
        Assert.Null(ui.Window.Content);
        Assert.Same(holder, elsewhere.Parent);
        Assert.Null(elsewhere.Window);
        ui.Frames();
    }

    /// <summary>An element that runs <see cref="Left"/> as it leaves its window, as a control's own code may.</summary>
    private sealed class LeavingElement : Element
    {
        public Action? Left { get; init; }

        protected override void OnDetached() => Left?.Invoke();
    }

    /// <summary>Clicks a button that closes the window; returns the button.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> ClickToClose(UIHarness ui)
    {
        var button = new Button("Close") { HorizontalAlignment = Alignment.Start, VerticalAlignment = Alignment.Start };
        button.Click += ui.Window.Close;
        ui.Window.Content = new Box(button);
        ui.Frames();
        var center = button.BoundsInWindow.Center;
        ui.Click(center.X, center.Y);
        return new WeakReference<Element>(button);
    }

    /// <summary>
    /// Elements that leave the tree are let go of at the next frame; a hidden view has none until it shows, so those
    /// that left before it hid are let go of as it hides, and those that leave while it is hidden as they leave, even
    /// when one asked to be brought into view in the frame that never came.
    /// </summary>
    [Fact]
    public void A_hidden_window_keeps_nothing_that_left_its_tree_alive()
    {
        using var ui = new UIHarness();
        var beforeHiding = DrawRemoveAndHide(ui);
        Collect();
        Assert.False(beforeHiding.TryGetTarget(out _), "What left the tree just before the view hid is still alive");

        var whileHidden = ReplaceContent(ui);
        Collect();
        Assert.False(whileHidden.TryGetTarget(out _), "What left the tree while the view was hidden is still alive");

        var askedToBeShown = AskToBeShownAndLeave(ui);
        Collect();
        Assert.False(askedToBeShown.TryGetTarget(out _), "What asked to be brought into view and then left is still alive");

        // Shown again, the window draws what it holds now, and repaints where the old content was.
        ui.View.SetVisible(true);
        Assert.Equal(1, ui.Frames());

        static void Collect()
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
    }

    /// <summary>Draws two boxes, removes the first and hides the view; returns the first.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> DrawRemoveAndHide(UIHarness ui)
    {
        var first = new TestBox(10, 10, Colors.Red);
        var panel = new StackPanel { first, new TestBox(20, 20, Colors.Blue) };
        ui.Window.Content = panel;
        ui.Frames();
        panel.Remove(first);
        ui.View.SetVisible(false);
        return new WeakReference<Element>(first);
    }

    /// <summary>Replaces the content, whose box the last frame drew; returns that box.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> ReplaceContent(UIHarness ui)
    {
        var drawn = ui.Window.Content!.GetChild(0);
        ui.Window.Content = new Box(new TestBox(30, 30, Colors.Green));
        return new WeakReference<Element>(drawn);
    }

    /// <summary>Puts a box in a scroller in the hidden window, has it ask to be shown and removes it; returns it.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> AskToBeShownAndLeave(UIHarness ui)
    {
        var box = new TestBox(30, 30, Colors.Green);
        var panel = new StackPanel { new TestBox(30, 400, Colors.Blue), box };
        ui.Window.Content = new ScrollView { Content = panel };
        box.BringIntoView();
        panel.Remove(box);
        return new WeakReference<Element>(box);
    }

    /// <summary>
    /// A handler run by a frame that closes the window and gives it new content stops the frame there: the platform
    /// drops it, and going on would draw the new content and keep it as what the last frame drew, which no frame lets
    /// go of.
    /// </summary>
    [Fact]
    public void A_frame_stops_where_its_handler_closed_the_window_and_keeps_nothing_given_after()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        ui.Frames();
        var given = CloseFromRendering(ui);
        Assert.False(ui.Window.IsOpen);
        ui.Window.Content!.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(given.TryGetTarget(out _), "The closed window keeps content given as a frame closed it alive");
        GC.KeepAlive(ui.Window);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> CloseFromRendering(UIHarness ui)
    {
        var box = new TestBox(10, 10, Colors.Blue);
        void Close(FrameTiming timing)
        {
            ui.Window.Rendering -= Close;
            ui.Window.Close();
            ui.Window.Content = new Box(box);
        }
        ui.Window.Rendering += Close;
        ui.Window.RequestFrame();
        ui.Platform.RenderFrames();
        return new WeakReference<Element>(box);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<Element> DrawAndClose(UIHarness ui)
    {
        var box = new TestBox(10, 10, Colors.Red);
        ui.Window.Content = new Box(box);
        ui.Frames();
        ui.Window.Close();
        return new WeakReference<Element>(box);
    }

    [Fact]
    public void What_changes_from_Rendering_is_drawn_in_that_frame_and_only_asking_brings_another()
    {
        var box = new TestBox(10, 10, Colors.Red);
        using var ui = new UIHarness(box);
        ui.Frames();
        var keepGoing = false;
        ui.Window.Rendering += _ =>
        {
            box.Fill = box.Fill == Colors.Red ? Colors.Blue : Colors.Red;
            box.ContentSize = new Size(box.ContentSize.Width + 1, 10);
            if (keepGoing) ui.Window.RequestFrame();
        };
        ui.Window.RequestFrame();
        Assert.Equal(1, ui.Frames());
        Assert.Equal((11f, Colors.Blue), (box.DesiredSize.Width, box.Fill));

        keepGoing = true;
        ui.Window.RequestFrame();
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.Equal(1, ui.Platform.RenderFrames());
        Assert.Equal(13f, box.DesiredSize.Width);
    }

    /// <summary>
    /// The per-frame events keep an event's ways: handlers run in the order added, a removal takes the last added equal
    /// to it, and a change made from a handler counts from the next frame.
    /// </summary>
    [Fact]
    public void Rendering_handlers_run_in_order_and_changes_from_a_handler_count_from_the_next_frame()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red));
        ui.Frames();
        var log = new List<string>();
        void A(FrameTiming _) => log.Add("a");
        void C(FrameTiming _) => log.Add("c");
        Action<FrameTiming> a = A, c = C;
        Action<FrameTiming>? b = null;
        b = _ =>
        {
            log.Add("b");
            // Gone from the next frame on; and one added now runs from then.
            ui.Window.Rendering -= b;
            ui.Window.Rendering += c;
        };
        ui.Window.Rendering += a;
        ui.Window.Rendering += b;
        ui.Window.Rendering += a;
        ui.Window.RequestFrame();
        ui.Frames();
        Assert.Equal(["a", "b", "a"], log);

        log.Clear();
        // The last "a" added goes: the first stays before "c".
        ui.Window.Rendering -= a;
        ui.Window.RequestFrame();
        ui.Frames();
        Assert.Equal(["a", "c"], log);
    }

    /// <summary>
    /// A control that starts and stops animating each frame, beside another that stays (pages sliding beside a running
    /// clock), adds and removes its handlers without allocating, as a multicast delegate would for every change.
    /// </summary>
    [Fact]
    public void Adding_and_removing_frame_handlers_beside_others_allocates_nothing()
    {
        using var ui = new UIHarness(new TestBox(10, 10, Colors.Red), checkFrames: false);
        ui.Frames();
        var frames = 0;
        Action<FrameTiming> stays = _ => frames++;
        Action<FrameTiming> comes = _ => { };
        Action after = () => { };
        ui.Window.Rendering += stays;
        ui.Window.LayoutUpdated += after;
        void Churn()
        {
            for (var i = 0; i < 50; i++)
            {
                ui.Window.Rendering += comes;
                ui.Window.LayoutUpdated += after;
                ui.Window.RequestFrame();
                ui.Platform.AdvanceTime(ui.Platform.Options.RefreshInterval);
                ui.Platform.RenderFrames();
                ui.Window.Rendering -= comes;
                ui.Window.LayoutUpdated -= after;
            }
        }
        Churn();
        Assert.Equal(50, frames);
        Assert.Equal(0, Cis.Testing.Allocations.Measure(Churn));
    }

    [Fact]
    public void After_layout_handlers_see_where_elements_ended_up_and_what_they_change_is_laid_out_in_the_same_frame()
    {
        var box = new TestBox(10, 10, Colors.Red);
        var scroll = new ScrollView { Content = box };
        using var ui = new UIHarness(scroll, new Size(100, 100));
        ui.Frames();
        var seen = new List<float>();
        ui.Window.LayoutUpdated += () =>
        {
            seen.Add(box.Bounds.Height);
            // Scroll to the bottom of the box once it is tall enough, which lays out again.
            if (box.Bounds.Height > 100) scroll.ScrollIntoView(new Rect(0, box.Bounds.Height - 1, 1, 1));
        };
        box.ContentSize = new Size(10, 300);
        Assert.Equal(1, ui.Frames());
        Assert.Equal(200, scroll.Offset.Y);
        // Raised again after its own change, which it left alone then.
        Assert.Equal([300f, 300f], seen);
    }

    [Fact]
    public void A_file_dialog_takes_the_keyboard_from_the_window_and_gives_it_back_to_the_element_that_had_it()
    {
        var box = new TestBox(50, 50) { Focusable = true };
        using var ui = new UIHarness(box);
        ui.Frames();
        Assert.True(box.Focus());
        var log = new List<string>();
        box.GotFocus += () => log.Add("got");
        box.LostFocus += () => log.Add("lost");

        IReadOnlyList<PickedFile>? chosen = null;
        async Task Choose() => chosen = await ui.Window.OpenFilesAsync(new OpenFileOptions { FileTypes = [new FileType("Text", ["txt"])] });
        // As app code does, on the UI thread.
        ui.Window.Dispatcher.Post(() => _ = Choose());
        ui.Frames();
        Assert.NotNull(ui.View.OpenFileRequest);
        Assert.False(ui.Window.HasFocus);
        Assert.Same(box, ui.Window.FocusedElement);

        ui.View.AnswerOpenFiles(new PickedFile("notes.txt", () => Stream.Null));
        ui.Frames();
        Assert.Equal("notes.txt", Assert.Single(chosen!).Name);
        Assert.True(ui.Window.HasFocus);
        Assert.Same(box, ui.Window.FocusedElement);
        Assert.Equal(["lost", "got"], log);

        Assert.Throws<InvalidOperationException>(() => { _ = new Window().OpenFilesAsync(new OpenFileOptions()); });
    }

    [Fact]
    public void The_save_and_folder_dialogs_give_the_window_their_answer_and_the_keyboard_back()
    {
        var box = new TestBox(50, 50) { Focusable = true };
        using var ui = new UIHarness(box);
        ui.Frames();
        Assert.True(box.Focus());
        var folder = Directory.CreateTempSubdirectory("cis-ui-dialogs-").FullName;
        try
        {
            SaveDestination? destination = null;
            async Task Save() => destination = await ui.Window.SaveFileAsync(new SaveFileOptions { SuggestedName = "notes.txt", FileTypes = [new FileType("Text", ["txt"])] });
            ui.Window.Dispatcher.Post(() => _ = Save());
            ui.Frames();
            Assert.Equal("notes.txt", ui.View.SaveFileRequest?.SuggestedName);
            Assert.False(ui.Window.HasFocus);
            // A second dialog while one is up is refused.
            Assert.Throws<InvalidOperationException>(() => { _ = ui.Window.OpenFolderAsync(new OpenFolderOptions()); });
            ui.View.AnswerSaveFile(System.IO.Path.Combine(folder, "notes.txt"));
            ui.Frames();
            Assert.Equal(System.IO.Path.Combine(folder, "notes.txt"), destination?.Path);
            Assert.True(ui.Window.HasFocus);
            Assert.Same(box, ui.Window.FocusedElement);

            PickedFolder? picked = null;
            var asked = false;
            async Task Choose()
            {
                picked = await ui.Window.OpenFolderAsync(new OpenFolderOptions { Title = "Choose a folder" });
                asked = true;
            }
            ui.Window.Dispatcher.Post(() => _ = Choose());
            ui.Frames();
            Assert.Equal("Choose a folder", ui.View.OpenFolderRequest?.Title);
            ui.View.CancelDialog();
            ui.Frames();
            Assert.True(asked);
            Assert.Null(picked);
            Assert.Same(box, ui.Window.FocusedElement);

            // One folder is one, whatever the options say of several; asked for several, all of them come.
            var several = new OpenFolderOptions { AllowMultiple = true };
            _ = ui.Window.OpenFolderAsync(several);
            Assert.False(ui.View.OpenFolderRequest?.AllowMultiple);
            ui.View.CancelDialog();
            ui.Frames();
            var inner = Directory.CreateDirectory(System.IO.Path.Combine(folder, "inner")).FullName;
            IReadOnlyList<PickedFolder> folders = [];
            async Task ChooseSeveral() => folders = await ui.Window.OpenFoldersAsync(several);
            ui.Window.Dispatcher.Post(() => _ = ChooseSeveral());
            ui.Frames();
            ui.View.AnswerFolder(folder, inner);
            ui.Frames();
            Assert.Equal([folder, inner], folders.Select(f => f.Path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }

        Assert.Throws<InvalidOperationException>(() => { _ = new Window().SaveFileAsync(new SaveFileOptions()); });
        Assert.Throws<InvalidOperationException>(() => { _ = new Window().OpenFolderAsync(new OpenFolderOptions()); });
        Assert.Throws<InvalidOperationException>(() => { _ = new Window().OpenFoldersAsync(new OpenFolderOptions()); });
    }

    [Fact]
    public void An_app_lists_its_open_windows_in_the_order_they_opened_and_lets_go_of_each_once_it_closes()
    {
        var platform = new Platform.Headless.HeadlessPlatform(new Platform.Headless.HeadlessOptions());
        var main = new Window { Title = "Main" };
        var app = new Application(() => main);
        Assert.Empty(app.Windows);
        platform.Launch(app);
        Assert.Equal([main], app.Windows);
        Assert.Same(app, main.Application);

        var second = new Window { Title = "Second" };
        second.Open(app);
        var direct = new Window();
        direct.Open(platform, app.Fonts);
        Assert.Equal([main, second], app.Windows);
        Assert.Null(direct.Application);

        main.Close();
        Assert.Equal([second], app.Windows);
        Assert.Null(main.Application);
        second.Close();
        direct.Close();
        Assert.Empty(app.Windows);
    }

    [Fact]
    public void An_apps_icon_set_before_launch_shows_from_the_start_and_one_set_later_replaces_it()
    {
        var platform = new Platform.Headless.HeadlessPlatform(new Platform.Headless.HeadlessOptions());
        var first = new Bitmap(2, 2, new byte[16]);
        var second = new Bitmap(4, 4, new byte[64]);
        var app = new Application(() => new Window()) { Icon = first };
        Assert.Null(platform.ApplicationIcon);
        platform.Launch(app);
        Assert.Same(first, platform.ApplicationIcon);

        app.Icon = second;
        Assert.Same(second, platform.ApplicationIcon);
        // Back to what the app was installed with.
        app.Icon = null;
        Assert.Null(platform.ApplicationIcon);
        app.MainWindow!.Close();
    }

    [Fact]
    public void An_app_installed_with_an_icon_keeps_it_whatever_icon_it_sets()
    {
        var platform = new Platform.Headless.HeadlessPlatform(new Platform.Headless.HeadlessOptions { HasInstalledIcon = true });
        var app = new Application(() => new Window()) { Icon = new Bitmap(2, 2, new byte[16]) };
        platform.Launch(app);
        Assert.Null(platform.ApplicationIcon);
        app.Icon = new Bitmap(4, 4, new byte[64]);
        Assert.Null(platform.ApplicationIcon);
        app.MainWindow!.Close();
    }
}
