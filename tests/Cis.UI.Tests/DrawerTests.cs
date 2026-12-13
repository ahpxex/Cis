using Cis.Platform;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>A drawer along an edge of what the app shows: its header always, its body while open.</summary>
public class DrawerTests
{
    private const float Width = 400;
    private const float Height = 400;

    private sealed class App
    {
        public readonly Signal<bool> Open = new(true);
        public readonly Signal<float> Length = new(150);
        public int Built;
    }

    private static (UIHarness Ui, Drawer Drawer) Make(App app, DrawerEdge edge = DrawerEdge.Bottom, float minContentLength = 0, Theme? theme = null,
        bool checkFrames = true, Size? size = null)
    {
        var ui = new UIHarness(Window("Drawer", size: size ?? new Size(Width, Height), theme: theme is { } given ? (Prop<Theme>?)given : null, content: () =>
            Drawer(app.Open, length: app.Length, edge: edge, minContentLength: minContentLength, accessibilityLabel: "Console",
                header: () =>
                {
                    Label("Console", margin: new Thickness(8, 6), verticalAlignment: Alignment.Center);
                    Button("Clear", style: ButtonStyle.Borderless);
                },
                drawer: () =>
                {
                    app.Built++;
                    // As a drawer's body does, it scrolls: the drawer may be dragged short.
                    ScrollView(content: () => Label("The app's output", margin: 8));
                },
                content: () => Label("The page", margin: 8))), checkFrames: checkFrames);
        ui.Frames();
        return (ui, (Drawer)ui.Window.Content!);
    }

    private static Rect ContentBounds(Drawer drawer) => drawer.Content.BoundsInWindow;

    [Fact]
    public void Open_it_keeps_its_length_as_the_window_grows_and_closed_it_is_its_header_with_the_body_kept()
    {
        var app = new App();
        var (ui, drawer) = Make(app);
        using var _ = ui;
        Assert.Equal(Height - 1 - 150, ContentBounds(drawer).Height);
        Assert.True(ui.Driver.Has("The app's output", AccessibilityRole.Text));
        ui.View.Resize(new Size(Width, 600));
        ui.Frames();
        Assert.Equal(600 - 1 - 150, ContentBounds(drawer).Height);

        ui.Driver.Click(ui.Driver.Find("Close Console", AccessibilityRole.Button));
        ui.Frames();
        Assert.False(app.Open.Value);
        Assert.Equal(150, app.Length.Value);
        Assert.False(ui.Driver.Has("The app's output", AccessibilityRole.Text));
        var closed = drawer.ClosedLength;
        Assert.True(closed > 20 && closed < 40, $"closed, it is its header: {closed}");
        Assert.Equal(600 - 1 - closed, ContentBounds(drawer).Height);
        // The header shows, at the bottom.
        Assert.Equal(600, drawer.Header.BoundsInWindow.Bottom, 1);

        ui.Driver.Click(ui.Driver.Find("Open Console", AccessibilityRole.Button));
        ui.Frames();
        Assert.True(app.Open.Value);
        Assert.Equal(600 - 1 - 150, ContentBounds(drawer).Height);
        Assert.Equal(1, app.Built);
    }

    [Fact]
    public void Its_body_is_built_the_first_time_it_opens()
    {
        var app = new App();
        app.Open.Value = false;
        var (ui, _) = Make(app);
        using var __ = ui;
        Assert.Equal(0, app.Built);
        app.Open.Value = true;
        ui.Frames();
        Assert.Equal(1, app.Built);
        Assert.True(ui.Driver.Has("The app's output", AccessibilityRole.Text));
    }

    [Fact]
    public void Dragged_down_to_its_header_it_closes_and_opens_again_as_long_as_before_the_drag_and_dragged_up_it_follows()
    {
        var app = new App();
        var (ui, drawer) = Make(app);
        using var _ = ui;
        var from = ui.Driver.PointOn(ui.Driver.Find("Console", AccessibilityRole.Splitter));
        // Step by step, as a hand drags: the lengths passed on the way down aren't kept.
        ui.Driver.Drag(from, new Point(from.X, Height - 2), steps: 40);
        ui.Frames();
        Assert.False(app.Open.Value);
        Assert.Equal(150, app.Length.Value);
        ui.Driver.Click(ui.Driver.Find("Open Console", AccessibilityRole.Button));
        ui.Frames();
        Assert.Equal(Height - 1 - 150, ContentBounds(drawer).Height);

        // From closed, dragged up: open where it is let go, shorter than it opens to otherwise.
        ui.Driver.Click(ui.Driver.Find("Close Console", AccessibilityRole.Button));
        ui.Frames();
        from = ui.Driver.PointOn(ui.Driver.Find("Console", AccessibilityRole.Splitter));
        ui.Driver.Drag(from, new Point(from.X, from.Y - 60), steps: 12);
        ui.Frames();
        Assert.True(app.Open.Value);
        Assert.Equal(drawer.ClosedLength + 60, app.Length.Value, 1);
        Assert.True(app.Length.Value < drawer.MinLength);
    }

    [Fact]
    public void The_divider_s_keys_and_assistive_technology_close_it_at_the_header_and_open_it_with_room()
    {
        var app = new App();
        var (ui, drawer) = Make(app);
        using var _ = ui;
        ui.Driver.Find("Console", AccessibilityRole.Splitter).Perform(AccessibilityActions.Focus);
        ui.Press(Key.End);
        ui.Frames();
        Assert.False(app.Open.Value);
        // A step up opens it to the length it had.
        ui.Press(Key.ArrowUp);
        ui.Frames();
        Assert.True(app.Open.Value);
        Assert.Equal(150, app.Length.Value);
        Assert.Equal(Height - 1 - 150, ContentBounds(drawer).Height);

        // Stepped short and closed, it opens again with room.
        for (var i = 0; i < 20 && app.Open.Value; i++) ui.Press(Key.ArrowDown);
        ui.Frames();
        Assert.False(app.Open.Value);
        Assert.True(app.Length.Value < drawer.MinLength, $"stepped down to {app.Length.Value}");
        Assert.True(ui.Driver.Find("Console", AccessibilityRole.Splitter).Perform(AccessibilityActions.Decrement));
        ui.Frames();
        Assert.True(app.Open.Value);
        Assert.Equal(drawer.MinLength, app.Length.Value);
    }

    [Fact]
    public void A_drag_the_system_takes_or_the_window_cuts_short_leaves_the_drawer_as_it_was()
    {
        var app = new App();
        var (ui, drawer) = Make(app);
        using var _ = ui;
        Point Divider() => ui.Driver.PointOn(ui.Driver.Find("Console", AccessibilityRole.Splitter));

        // Open, dragged shut, taken by the system: open as long as it was.
        var from = Divider();
        ui.Down(from.X, from.Y);
        for (var y = from.Y; y < Height - 2; y += 10) ui.Move(from.X, y);
        Assert.False(app.Open.Value);
        ui.Pointer(PointerEventKind.Cancel, from.X, Height - 2);
        ui.Frames();
        Assert.True(app.Open.Value);
        Assert.Equal(150, app.Length.Value);

        // Closed, dragged open, taken by the system: closed, to open as long as it was.
        drawer.Close();
        ui.Frames();
        from = Divider();
        ui.Down(from.X, from.Y);
        for (var y = from.Y; y > from.Y - 80; y -= 10) ui.Move(from.X, y);
        Assert.True(app.Open.Value);
        ui.Pointer(PointerEventKind.Cancel, from.X, from.Y - 80);
        ui.Frames();
        Assert.False(app.Open.Value);
        Assert.Equal(150, app.Length.Value);

        // Open, dragged shut, the drawer leaving its window: as it was.
        drawer.Open();
        ui.Frames();
        from = Divider();
        ui.Down(from.X, from.Y);
        for (var y = from.Y; y < Height - 2; y += 10) ui.Move(from.X, y);
        ui.Window.Content = null;
        Assert.True(app.Open.Value);
        Assert.Equal(150, app.Length.Value);
        drawer.Dispose();
    }

    [Fact]
    public void Opened_by_the_app_it_opens_with_room_and_says_so_through_the_signals()
    {
        var app = new App();
        app.Open.Value = false;
        app.Length.Value = 40;
        var (ui, drawer) = Make(app);
        using var _ = ui;
        Assert.Equal(40, app.Length.Value);
        app.Open.Value = true;
        ui.Frames();
        Assert.Equal(drawer.MinLength, app.Length.Value);
        Assert.Equal(Height - 1 - drawer.MinLength, ContentBounds(drawer).Height);
        // The app's length, open.
        app.Length.Value = 200;
        ui.Frames();
        Assert.Equal(Height - 1 - 200, ContentBounds(drawer).Height);
    }

    [Fact]
    public void In_a_window_too_short_for_the_content_s_least_length_the_header_stays_in_view()
    {
        var app = new App();
        var (ui, drawer) = Make(app, minContentLength: 300, size: new Size(Width, 200));
        using var _ = ui;
        Assert.True(drawer.Header.BoundsInWindow.Bottom <= 200 + 0.5f, $"the header, at {drawer.Header.BoundsInWindow}, shows");
        drawer.Close();
        ui.Frames();
        Assert.Equal(200, drawer.Header.BoundsInWindow.Bottom, 1);
        Assert.Equal(200 - 1 - drawer.ClosedLength, ContentBounds(drawer).Height, 1);
    }

    [Fact]
    public void In_a_stack_measured_with_room_it_won_t_have_its_header_stays_in_view()
    {
        // A stack measures it with unlimited height, then gives it what it asked for: less than the content's least
        // length and the header.
        var open = new Signal<bool>(false);
        using var ui = new UIHarness(Window("Drawer", size: new Size(Width, Height), content: () =>
            StackPanel(content: () =>
                Drawer(open, minContentLength: 80, header: () => Label("Console", margin: new Thickness(8, 6)), content: () => Label("Page")))));
        ui.Frames();
        var drawer = (Drawer)((Panel)ui.Window.Content!).GetChild(0);
        var header = drawer.Header.Parent!.BoundsInWindow;
        Assert.True(header.Bottom <= drawer.BoundsInWindow.Bottom + 0.5f, $"the header, at {header}, is within the drawer, at {drawer.BoundsInWindow}");
    }

    [Theory]
    [InlineData(DrawerEdge.Bottom)]
    [InlineData(DrawerEdge.Top)]
    [InlineData(DrawerEdge.End)]
    [InlineData(DrawerEdge.Start)]
    public void On_each_edge_the_header_runs_along_the_divider_and_the_body_beyond_it(DrawerEdge edge)
    {
        var app = new App();
        var (ui, drawer) = Make(app, edge);
        using var _ = ui;
        var content = ContentBounds(drawer);
        var header = drawer.Header.Parent!.BoundsInWindow;
        var body = drawer.Body.BoundsInWindow;
        switch (edge)
        {
            case DrawerEdge.Bottom:
                Assert.Equal(Height - 1 - 150, content.Height);
                Assert.Equal(content.Bottom + 1, header.Y);
                Assert.Equal(header.Bottom + 1, body.Y);
                Assert.Equal(Height, body.Bottom);
                break;
            case DrawerEdge.Top:
                Assert.Equal(Height - 1 - 150, content.Height);
                Assert.Equal(0, body.Y);
                Assert.Equal(body.Bottom + 1, header.Y);
                Assert.Equal(header.Bottom + 1, content.Y);
                break;
            case DrawerEdge.End:
                Assert.Equal(Width - 1 - 150, content.Width);
                Assert.Equal(content.Right + 1, header.X);
                Assert.Equal(header.Right + 1, body.X);
                Assert.Equal(Width, body.Right);
                break;
            default:
                Assert.Equal(Width - 1 - 150, content.Width);
                Assert.Equal(0, body.X);
                Assert.Equal(body.Right + 1, header.X);
                Assert.Equal(header.Right + 1, content.X);
                break;
        }
        // Closed, it is its header, its button pointing the way it opens.
        ui.Driver.Click(ui.Driver.Find("Close Console", AccessibilityRole.Button));
        ui.Frames();
        var along = edge is DrawerEdge.Start or DrawerEdge.End ? Width : Height;
        var length = edge is DrawerEdge.Start or DrawerEdge.End ? ContentBounds(drawer).Width : ContentBounds(drawer).Height;
        Assert.Equal(along - 1 - drawer.ClosedLength, length, 1);
    }

    [Fact]
    public void The_divider_and_the_button_read_out_the_drawer_s_name_as_it_changes()
    {
        var name = new Signal<string>("Console");
        var open = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Drawer", size: new Size(Width, Height), content: () =>
            Drawer(open, accessibilityLabel: Bind(() => name.Value), header: () => Label("Header"), content: () => Label("Page"))));
        ui.Frames();
        Assert.True(ui.Driver.Has("Console", AccessibilityRole.Splitter));
        Assert.True(ui.Driver.Has("Close Console", AccessibilityRole.Button));
        name.Value = "Output";
        ui.Frames();
        Assert.True(ui.Driver.Has("Output", AccessibilityRole.Splitter));
        Assert.True(ui.Driver.Has("Close Output", AccessibilityRole.Button));
    }

    [Fact]
    public void Built_open_it_is_as_long_as_the_app_says_however_short()
    {
        var app = new App();
        app.Length.Value = 80;
        var (ui, drawer) = Make(app);
        using var _ = ui;
        Assert.Equal(80, app.Length.Value);
        Assert.Equal(Height - 1 - 80, ContentBounds(drawer).Height);
    }

    [Theory]
    [InlineData("button")]
    [InlineData("drag")]
    [InlineData("signal")]
    public void Closed_with_focus_in_its_body_it_keeps_the_keyboard_on_its_button(string how)
    {
        var app = new App();
        using var ui = new UIHarness(Window("Drawer", size: new Size(Width, Height), content: () =>
            Drawer(app.Open, length: app.Length, accessibilityLabel: "Console",
                header: () => Label("Console", margin: new Thickness(8, 6)),
                drawer: () => TextBox(new Signal<string>(""), accessibilityLabel: "Filter", margin: 8, verticalAlignment: Alignment.Start),
                content: () => Button("In the page"))));
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Filter", AccessibilityRole.TextField));
        Assert.Equal("Filter", ui.Window.FocusedElement?.ResolveAccessibilityLabel());
        switch (how)
        {
            case "button":
                ui.Driver.Click(ui.Driver.Find("Close Console", AccessibilityRole.Button));
                break;
            case "drag":
                var from = ui.Driver.PointOn(ui.Driver.Find("Console", AccessibilityRole.Splitter));
                ui.Driver.Drag(from, new Point(from.X, Height - 2), steps: 20);
                break;
            default:
                app.Open.Value = false;
                break;
        }
        ui.Frames();
        Assert.False(app.Open.Value);
        Assert.Equal("Open Console", ui.Window.FocusedElement?.ResolveAccessibilityLabel());
        // Tab goes on from there: the divider (a split view's comes after its panes), then round to the page.
        ui.Press(Key.Tab);
        Assert.Equal("Console", ui.Window.FocusedElement?.ResolveAccessibilityLabel());
        ui.Press(Key.Tab);
        Assert.Equal("In the page", ui.Window.FocusedElement?.ResolveAccessibilityLabel());
    }

    [Fact]
    public void Its_header_can_be_given_a_length_a_background_and_room_all_along_the_divider()
    {
        var app = new App();
        app.Open.Value = false;
        using var ui = new UIHarness(Window("Drawer", size: new Size(Width, Height), content: () =>
            Drawer(app.Open, length: app.Length, headerLength: 30, headerBackground: Colors.Red, headerPadding: new Thickness(4, 0, 4, 0),
                header: () => Label("Console", verticalAlignment: Alignment.Center), content: () => Label("Page"))));
        ui.Frames();
        var drawer = (Drawer)ui.Window.Content!;
        Assert.Equal(30, drawer.ClosedLength);
        Assert.Equal(Height - 1 - 30, ContentBounds(drawer).Height);
        var strip = drawer.Header.Parent!;
        Assert.Equal(new Rect(0, Height - 30, Width, 30), strip.BoundsInWindow);
        Assert.Equal(4, drawer.Header.BoundsInWindow.X);
        Assert.Equal(Width - 4, drawer.OpenButton.BoundsInWindow.Right);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void A_drawer_draws_in_both_themes(string scheme)
    {
        var app = new App();
        var (ui, _) = Make(app, theme: scheme == "dark" ? Theme.Dark : Theme.Light, size: new Size(360, 240));
        using var __ = ui;
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"drawer-{scheme}");
    }

    [Theory]
    [InlineData(DrawerEdge.Bottom, false)]
    [InlineData(DrawerEdge.End, true)]
    [InlineData(DrawerEdge.End, false)]
    public void A_drawer_draws_on_its_edge_open_and_closed(DrawerEdge edge, bool open)
    {
        var app = new App();
        app.Open.Value = open;
        using var ui = new UIHarness(Window("Drawer", size: new Size(360, 240), content: () =>
            Drawer(app.Open, length: app.Length, edge: edge, accessibilityLabel: "Inspector",
                header: () =>
                {
                    if (edge == DrawerEdge.End)
                    {
                        Icon(Icons.Info, size: 16, margin: 6, accessibilityLabel: "Info");
                        Icon(Icons.Settings, size: 16, margin: 6, accessibilityLabel: "Settings");
                    }
                    else
                    {
                        Label("Inspector", margin: new Thickness(8, 6));
                    }
                },
                drawer: () => Label("Details of what is chosen", margin: 8, wrapping: TextWrapping.Wrap),
                content: () => Label("The page", margin: 8))));
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"drawer-{edge.ToString().ToLowerInvariant()}-{(open ? "open" : "closed")}");
    }

    [Fact]
    public void Dragging_the_divider_and_opening_and_closing_allocate_nothing()
    {
        var app = new App();
        var (ui, drawer) = Make(app, checkFrames: false);
        using var _ = ui;
        var from = ui.Driver.PointOn(ui.Driver.Find("Console", AccessibilityRole.Splitter));
        void Go()
        {
            ui.Down(from.X, from.Y);
            for (var i = 1; i <= 4; i++)
            {
                ui.Move(from.X, from.Y - (i * 10));
                ui.Platform.RenderFrames();
            }
            ui.Up(from.X, from.Y);
            ui.Platform.RenderFrames();
            drawer.Toggle();
            ui.Platform.RenderFrames();
            drawer.Toggle();
            ui.Platform.RenderFrames();
        }
        for (var i = 0; i < 40; i++) Go();
        Allocations.SkipUnlessOptimized();
        Assert.Equal(0, Allocations.Measure(Go));
    }
}
