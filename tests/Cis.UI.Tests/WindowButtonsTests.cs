using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>The window's buttons, which the window draws where the system draws none over an overlaid title bar (Windows).</summary>
public class WindowButtonsTests
{
    private static readonly HeadlessOptions s_drawsButtons = new() { HandlerDrawsWindowButtons = true, OverlayTitleBarHeight = 32 };

    private static Window Make(Element? content = null, WindowAbilities abilities = WindowAbilities.All) => new()
    {
        InitialSize = new Size(400, 160),
        TitleBar = TitleBarStyle.Overlay,
        ExtendsIntoSafeArea = true,
        Abilities = abilities,
        Content = content ?? new TestBox(),
    };

    // The pixels of the view's top right corner, width by height points.
    private static byte[] TopRight(HeadlessView view, int width, int height)
    {
        var scale = (int)view.Metrics.Scale;
        var (w, h) = (width * scale, height * scale);
        var pixels = new byte[w * h * 4];
        var source = view.Pixels;
        for (var y = 0; y < h; y++)
        {
            source.Slice(((y * view.PixelWidth) + view.PixelWidth - w) * 4, w * 4).CopyTo(pixels.AsSpan(y * w * 4));
        }
        return pixels;
    }

    private static Point CenterOf(IAccessibilityNode node) => new(node.Bounds.X + (node.Bounds.Width / 2), node.Bounds.Y + (node.Bounds.Height / 2));

    [Fact]
    public void The_window_draws_its_buttons_at_the_right_end_of_the_strip_and_says_where_they_are()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsButtons);
        var minimize = ui.Driver.Find("Minimize", AccessibilityRole.Button);
        var maximize = ui.Driver.Find("Maximize", AccessibilityRole.Button);
        var close = ui.Driver.Find("Close", AccessibilityRole.Button);
        Assert.Equal(new Rect(400 - 3 * 46, 0, 46, 32), minimize.Bounds);
        Assert.Equal(new Rect(400 - 2 * 46, 0, 46, 32), maximize.Bounds);
        Assert.Equal(new Rect(400 - 46, 0, 46, 32), close.Bounds);

        IViewHandler handler = window;
        Assert.Equal(WindowRegion.MinimizeButton, handler.HitTestWindow(CenterOf(minimize)));
        Assert.Equal(WindowRegion.MaximizeButton, handler.HitTestWindow(CenterOf(maximize)));
        Assert.Equal(WindowRegion.CloseButton, handler.HitTestWindow(CenterOf(close)));
        // The rest of the strip is the title bar; below it, the content.
        Assert.Equal(WindowRegion.TitleBar, handler.HitTestWindow(new Point(100, 10)));
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(100, 100)));
        Assert.Empty(window.AuditLayout());
        Assert.Contains("Drawn by the window itself:", window.DescribeLayout(), StringComparison.Ordinal);
    }

    [Fact]
    public void Where_the_system_draws_them_the_window_draws_none()
    {
        var window = Make();
        using var ui = new UIHarness(window);
        Assert.Null(ui.Driver.TryFind("Close", AccessibilityRole.Button));
        Assert.Null(window.WindowButtons);
        Assert.Equal(WindowRegion.TitleBar, ((IViewHandler)window).HitTestWindow(new Point(390, 10)));
    }

    [Fact]
    public void A_window_with_a_title_bar_of_the_systems_has_no_buttons_of_the_windows()
    {
        var window = Make();
        window.TitleBar = TitleBarStyle.Standard;
        using var ui = new UIHarness(window, s_drawsButtons);
        Assert.Null(window.WindowButtons);
    }

    [Fact]
    public void The_buttons_minimize_maximize_restore_and_close_the_window()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsButtons);
        ui.Driver.Click(ui.Driver.Find("Maximize", AccessibilityRole.Button));
        ui.Frames();
        Assert.True(window.IsMaximized);
        // Maximized, it restores.
        ui.Driver.Click(ui.Driver.Find("Restore", AccessibilityRole.Button));
        ui.Frames();
        Assert.False(window.IsMaximized);
        Assert.NotNull(ui.Driver.TryFind("Maximize", AccessibilityRole.Button));

        ui.Driver.Click(ui.Driver.Find("Minimize", AccessibilityRole.Button));
        ui.Frames();
        Assert.True(window.IsMinimized);
        Assert.True(window.Restore());
        ui.Frames();

        // Closing asks the app first, as the user closing it does.
        var asked = 0;
        window.Closing += request =>
        {
            asked++;
            request.Cancel = asked == 1;
        };
        ui.Driver.Click(ui.Driver.Find("Close", AccessibilityRole.Button));
        ui.Frames();
        Assert.True(window.IsOpen);
        ui.Driver.Click(ui.Driver.Find("Close", AccessibilityRole.Button));
        Assert.False(window.IsOpen);
        Assert.Equal(2, asked);
    }

    [Fact]
    public void In_full_screen_there_is_no_strip_and_no_buttons_until_it_leaves()
    {
        var window = Make();
        using var ui = new UIHarness(window, s_drawsButtons);
        window.SetFullScreen(true);
        ui.Frames();
        Assert.True(window.IsFullScreen);
        Assert.Equal(0, window.SafeArea.Top);
        Assert.Null(ui.Driver.TryFind("Minimize", AccessibilityRole.Button));
        Assert.Null(ui.Driver.TryFind("Close", AccessibilityRole.Button));
        IViewHandler handler = window;
        Assert.Equal(WindowRegion.Content, handler.HitTestWindow(new Point(ui.View.Metrics.Size.Width - 10, 2)));
        Assert.Empty(window.AuditLayout());

        window.SetFullScreen(false);
        ui.Frames();
        Assert.False(window.IsFullScreen);
        Assert.Equal(new Rect(400 - 46, 0, 46, 32), ui.Driver.Find("Close", AccessibilityRole.Button).Bounds);
        Assert.Equal(WindowRegion.CloseButton, handler.HitTestWindow(new Point(400 - 10, 2)));
    }

    [Fact]
    public void Pressing_a_button_leaves_the_keyboard_where_it_was()
    {
        var box = new TextBox("text");
        var window = Make(box);
        using var ui = new UIHarness(window, s_drawsButtons);
        Assert.True(box.Focus());
        ui.Frames();
        ui.Driver.Click(ui.Driver.Find("Maximize", AccessibilityRole.Button));
        ui.Frames();
        Assert.True(box.IsFocused);
        // Nor does Tab go to them.
        ui.Press(Key.Tab);
        ui.Frames();
        Assert.True(box.IsFocused);
    }

    [Fact]
    public void The_buttons_follow_what_the_window_may_do()
    {
        var window = Make(abilities: WindowAbilities.Resize | WindowAbilities.Minimize);
        using var ui = new UIHarness(window, s_drawsButtons);
        // Maximize can't: shown, disabled, as Windows shows it.
        Assert.True(ui.Driver.Find("Maximize", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));
        Assert.False(ui.Driver.Find("Minimize", AccessibilityRole.Button).States.HasFlag(AccessibilityStates.Disabled));

        // Neither: only close, which can't either.
        window.Abilities = WindowAbilities.None;
        ui.Frames();
        Assert.Null(ui.Driver.TryFind("Minimize", AccessibilityRole.Button));
        Assert.Null(ui.Driver.TryFind("Maximize", AccessibilityRole.Button));
        var close = ui.Driver.Find("Close", AccessibilityRole.Button);
        Assert.True(close.States.HasFlag(AccessibilityStates.Disabled));
        Assert.Equal(new Rect(400 - 46, 0, 46, 32), close.Bounds);
        ui.Click(CenterOf(close).X, CenterOf(close).Y);
        Assert.True(window.IsOpen);
    }

    [Fact]
    public void A_modal_in_the_window_leaves_the_buttons_be()
    {
        var open = new Signal<bool>(false);
        var window = Window("Modal", size: new Size(400, 200), titleBar: TitleBarStyle.Overlay, extendsIntoSafeArea: true,
            content: () => StackPanel(padding: new Thickness(20, 40, 20, 20), content: () =>
            {
                Button("Behind");
                Dialog(open, "Leave?", message: "Something to answer.");
            }));
        using var ui = new UIHarness(window, s_drawsButtons);
        open.Value = true;
        ui.Frames();
        Assert.NotNull(ui.Driver.Find("Leave?", AccessibilityRole.Dialog));
        ui.Driver.Click(ui.Driver.Find("Close", AccessibilityRole.Button));
        Assert.False(window.IsOpen);
    }

    [Fact]
    public void Over_a_page_the_app_says_is_dark_a_light_window_draws_them_as_a_dark_one_does()
    {
        // The buttons' pixels over a dark page, the window's theme and the appearance it gives as asked.
        static byte[] Buttons(Theme theme, ColorScheme? appearance, ColorScheme? thenAppearance = null)
        {
            var window = Make(new TestBox(fill: Theme.Dark.Background));
            window.Theme = theme;
            window.Appearance = appearance;
            window.InitialSize = new Size(160, 32);
            using var ui = new UIHarness(window, s_drawsButtons);
            if (thenAppearance is not null || appearance is not null)
            {
                window.Appearance = thenAppearance;
                ui.Frames();
            }
            return TopRight(ui.View, 160, 32);
        }

        var dark = Buttons(Theme.Dark, null);
        var light = Buttons(Theme.Light, null);
        Assert.NotEqual(light, dark);
        Assert.Equal(dark, Buttons(Theme.Light, null, thenAppearance: ColorScheme.Dark));
        // Given from the start, and back to the window's own theme once the app no longer says so.
        Assert.Equal(light, Buttons(Theme.Light, ColorScheme.Dark, thenAppearance: null));
        // The same appearance as the theme's leaves the window's own theme (an app's dark theme, not the framework's).
        Assert.Equal(dark, Buttons(Theme.Dark, ColorScheme.Dark, thenAppearance: ColorScheme.Dark));
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void They_draw_as_Windows_draws_its_own(string scheme)
    {
        var window = Make();
        window.Theme = scheme == "dark" ? Theme.Dark : Theme.Light;
        window.InitialSize = new Size(160, 32);
        using var ui = new UIHarness(window, s_drawsButtons);
        // The close button under the pointer, red.
        var close = ui.Driver.Find("Close", AccessibilityRole.Button);
        ui.Move(CenterOf(close).X, CenterOf(close).Y);
        ui.Frames();
        Snapshot.Match(ui.View.Pixels, ui.View.PixelWidth, ui.View.PixelHeight, $"window-buttons-{scheme}");

        // Maximized: restore; another window having the keyboard fades the glyphs.
        Assert.True(window.Maximize());
        ui.View.SetFocus(false);
        ui.Move(10, 100);
        ui.Frames();
        Snapshot.Match(TopRight(ui.View, 160, 32), 160 * (int)ui.View.Metrics.Scale, 32 * (int)ui.View.Metrics.Scale, $"window-buttons-{scheme}-maximized-inactive");
    }
}
