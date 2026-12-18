using Cis.Testing;
namespace Cis.Platform.Headless.Tests;

public partial class HeadlessTests
{
    [Fact]
    public void A_window_minimized_is_hidden_and_comes_back_where_it_was()
    {
        var platform = new HeadlessPlatform();
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(400, 300) }, handler);
        var bounds = view.Placement!.Value.Bounds;

        Assert.True(view.TrySetMinimized(true));
        Assert.Equal(new WindowPlacement(bounds, false, false, true), view.Placement);
        Assert.Equal(new WindowPlacement(bounds, false, false, true), handler.Placements[^1]);
        Assert.False(view.IsVisible);
        Assert.Equal(["visible False"], handler.Calls);
        // Minimized, it can't be moved or resized; asked again, nothing more is told.
        Assert.False(view.TryMove(Point.Zero));
        Assert.False(view.TryResize(new Size(10, 10)));
        Assert.Throws<InvalidOperationException>(() => view.Move(Point.Zero));
        Assert.True(view.TrySetMinimized(true));
        Assert.Single(handler.Placements);

        // A frame asked for meanwhile waits until it shows again.
        view.RequestFrame();
        handler.Calls.Clear();
        Assert.Equal(0, platform.RenderFrames());
        Assert.True(view.TrySetMinimized(false));
        Assert.Equal(new WindowPlacement(bounds, false), view.Placement);
        Assert.True(view.IsVisible);
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal(["visible True", "frame"], handler.Calls);
    }

    [Fact]
    public void A_window_maximized_fills_the_main_screen_and_goes_back_to_its_bounds()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { MainScreen = new Rect(0, 0, 1000, 700) });
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(400, 300), MaxSize = new Size(float.PositiveInfinity, 600) }, handler);
        var bounds = view.Placement!.Value.Bounds;

        // As large as the screen allows, kept to its largest size; where it goes back to stays its bounds.
        Assert.True(view.TrySetMaximized(true));
        Assert.Equal(new Size(1000, 600), view.Metrics.Size);
        Assert.Equal(new WindowPlacement(bounds, false, true), view.Placement);
        Assert.Equal(["metrics 1000x600@1"], handler.Calls);
        Assert.True(view.TrySetMaximized(false));
        Assert.Equal(new WindowPlacement(bounds, false), view.Placement);
        Assert.Equal(new Size(400, 300), view.Metrics.Size);

        // Moved by the user, a maximized window is no longer maximized, at the size it has.
        Assert.True(view.TrySetMaximized(true));
        view.Move(new Point(5, 5));
        Assert.Equal(new WindowPlacement(new Rect(5, 5, 1000, 600), false), view.Placement);

        // Maximizing a minimized window brings it back too.
        Assert.True(view.TrySetMinimized(true));
        Assert.True(view.TrySetMaximized(true));
        Assert.False(view.Placement!.Value.IsMinimized);
        Assert.True(view.Placement!.Value.IsMaximized);
        Assert.True(view.IsVisible);

        // In full screen there is neither.
        Assert.True(view.TrySetFullScreen(true));
        platform.RunPending();
        Assert.False(view.TrySetMaximized(false));
        Assert.False(view.TrySetMinimized(true));
        Assert.False(view.Placement!.Value.IsMaximized);

        // Kept maximized or minimized, a window opens so, going back to the bounds kept.
        var kept = new WindowPlacement(new Rect(50, 60, 300, 200), false, true);
        var maximized = (HeadlessView)platform.CreateView(new ViewOptions { Placement = kept }, new RecordingHandler());
        Assert.Equal(kept, maximized.Placement);
        Assert.Equal(new Size(1000, 700), maximized.Metrics.Size);
        var minimized = (HeadlessView)platform.CreateView(new ViewOptions { Placement = kept with { IsMaximized = false, IsMinimized = true } }, new RecordingHandler());
        Assert.True(minimized.Placement!.Value.IsMinimized);
        Assert.False(minimized.IsVisible);
    }

    [Fact]
    public void A_window_keeps_to_its_maximum_size_and_the_minimum_wins_over_it()
    {
        var platform = new HeadlessPlatform();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(800, 600), MaxSize = new Size(500, float.PositiveInfinity) }, new RecordingHandler());
        Assert.Equal(new Size(500, 600), view.Metrics.Size);
        view.Resize(new Size(900, 900));
        Assert.Equal(new Size(500, 900), view.Metrics.Size);
        Assert.True(view.TrySetMaxSize(new Size(400, 300)));
        Assert.Equal(new Size(400, 300), view.Metrics.Size);
        Assert.True(view.TrySetMinSize(new Size(450, 0)));
        Assert.Equal(new Size(450, 300), view.Metrics.Size);
        Assert.True(view.TryResize(new Size(1000, 1000)));
        Assert.Equal(new Size(450, 300), view.Metrics.Size);
        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetMaxSize(new Size(-1, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => view.TrySetMaxSize(new Size(float.NaN, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() => platform.CreateView(new ViewOptions { MaxSize = new Size(-5, 0) }, new RecordingHandler()));
    }

    [Fact]
    public void A_hidden_window_is_not_seen_and_activating_shows_it_with_the_keyboard()
    {
        var platform = new HeadlessPlatform();
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(40, 30), Hidden = true }, handler);
        var other = (HeadlessView)platform.CreateView(new ViewOptions { Size = new Size(40, 30) }, new RecordingHandler());
        other.SetFocus(true);

        // Opened hidden: no frame until it shows, which it does drawn.
        Assert.True(view.IsHidden);
        Assert.False(view.IsVisible);
        Assert.Equal(1, platform.RenderFrames());
        Assert.True(view.TrySetHidden(false));
        Assert.False(view.IsHidden);
        Assert.Equal(1, platform.RenderFrames());
        Assert.Equal(["visible True", "frame"], handler.Calls);
        Assert.False(view.IsFocused);

        // Hidden with the keyboard, it loses it.
        view.SetFocus(true);
        handler.Calls.Clear();
        Assert.True(view.TrySetHidden(true));
        Assert.Equal(["focus False", "visible False"], handler.Calls);

        // Activated: shown, brought back and given the keyboard, which the other window loses.
        other.SetFocus(true);
        Assert.True(view.TrySetMinimized(true));
        Assert.False(view.IsHidden);
        Assert.True(view.TrySetHidden(true));
        handler.Calls.Clear();
        Assert.True(view.TryActivate());
        Assert.False(view.IsHidden);
        Assert.False(view.Placement!.Value.IsMinimized);
        Assert.True(view.IsVisible);
        Assert.True(view.IsFocused);
        Assert.False(other.IsFocused);
        Assert.Equal(1, view.Activations);
        Assert.Equal(["visible True", "focus True"], handler.Calls[^2..]);
    }

    [Fact]
    public void What_the_user_may_do_with_a_window_holds_back_the_user_only()
    {
        var platform = new HeadlessPlatform();
        var handler = new RecordingHandler();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { Abilities = WindowAbilities.Resize | WindowAbilities.Minimize }, handler);
        Assert.Equal(WindowAbilities.Resize | WindowAbilities.Minimize, view.Abilities);

        // The user's close does nothing, the handler not even asked; the app's still closes it.
        Assert.False(view.RequestClose());
        Assert.DoesNotContain("close requested", handler.Calls);
        Assert.True(view.TrySetAbilities(WindowAbilities.All));
        Assert.True(view.RequestClose());

        var single = new HeadlessPlatform(new HeadlessOptions { SupportsMultipleViews = false });
        var only = (HeadlessView)single.CreateView(new ViewOptions(), new RecordingHandler());
        Assert.False(only.TrySetAbilities(WindowAbilities.None));
        Assert.False(only.TrySetMaxSize(new Size(10, 10)));
        Assert.False(only.TrySetMinimized(true));
        Assert.False(only.TrySetMaximized(true));
        Assert.False(only.TrySetHidden(true));
        Assert.False(only.TrySetRepresentedFile(TestPaths.Rooted("/tmp/a.txt")));
        Assert.False(only.TrySetDocumentEdited(true));
        Assert.True(only.TryActivate());
        Assert.True(only.IsFocused);
    }

    [Fact]
    public void A_window_names_its_file_and_marks_it_edited_and_has_no_tabs_here()
    {
        var platform = new HeadlessPlatform();
        var view = (HeadlessView)platform.CreateView(new ViewOptions { TabGroup = "documents", OpensAsTab = true }, new RecordingHandler());
        var other = (HeadlessView)platform.CreateView(new ViewOptions { TabGroup = "documents" }, new RecordingHandler());
        Assert.True(view.TrySetRepresentedFile(TestPaths.Rooted("/tmp/notes.txt")));
        Assert.Equal(TestPaths.Rooted("/tmp/notes.txt"), view.RepresentedFile);
        Assert.Throws<ArgumentException>(() => view.TrySetRepresentedFile("notes.txt"));
        Assert.True(view.TrySetRepresentedFile(null));
        Assert.Null(view.RepresentedFile);
        Assert.True(view.TrySetDocumentEdited(true));
        Assert.True(view.IsDocumentEdited);

        // The group is recorded; tabs are macOS's own, so none here.
        Assert.False(platform.SupportsWindowTabs);
        Assert.Equal("documents", view.TabGroup);
        Assert.True(view.OpensAsTab);
        Assert.False(view.TryAddTab(other));
        Assert.Throws<ArgumentException>(() => view.TryAddTab(view));
        Assert.Throws<ArgumentException>(() => view.TryAddTab(new HeadlessPlatform().CreateView(new ViewOptions(), new RecordingHandler())));
    }

    [Fact]
    public void Where_the_system_shows_no_file_or_unsaved_changes_with_a_window_they_are_refused()
    {
        var platform = new HeadlessPlatform(new HeadlessOptions { ShowsWindowDocuments = false });
        Assert.False(platform.ShowsWindowDocuments);
        var view = (HeadlessView)platform.CreateView(new ViewOptions(), new RecordingHandler());
        Assert.False(view.TrySetRepresentedFile(TestPaths.Rooted("/tmp/notes.txt")));
        Assert.False(view.TrySetDocumentEdited(true));
        Assert.Null(view.RepresentedFile);
        Assert.False(view.IsDocumentEdited);
        // Still checked: a relative path is the app's mistake wherever it runs.
        Assert.Throws<ArgumentException>(() => view.TrySetRepresentedFile("notes.txt"));
    }
}
