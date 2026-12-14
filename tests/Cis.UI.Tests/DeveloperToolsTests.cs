using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using Cis.UI.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// The developer tools' shortcut (<see cref="DeveloperToolsShortcut"/>): a window of an app with tools
/// (<see cref="Application.DeveloperTools"/>) takes it before its elements; without them it is any other key.
/// </summary>
public class DeveloperToolsTests
{
    private sealed class Tools : IDeveloperTools
    {
        public List<Window> Opened { get; } = new();

        public void Open(Window window) => Opened.Add(window);
    }

    private sealed record Launched(HeadlessPlatform Platform, Application App, WindowSession Session, Signal<string> Typed, List<Key> Seen) : IDisposable
    {
        public void Dispose() => Session.Window.Close();
    }

    /// <summary>Launches an app whose window has a text box with focus and a handler that takes every key it sees.</summary>
    private static Launched Launch(KeyBindingStyle keyBindings, IDeveloperTools? tools)
    {
        var platform = new HeadlessPlatform(TestSystemFonts.With(new HeadlessOptions { KeyBindings = keyBindings }));
        var typed = new Signal<string>("");
        var seen = new List<Key>();
        var app = new Application(() => Window("App", size: new Size(300, 120), content: () => StackPanel(
            onKeyDown: e =>
            {
                seen.Add(e.Key);
                e.Handled = true;
            },
            content: () => TextBox(typed, height: 30, autoFocus: true))));
        app.DeveloperTools = tools;
        platform.Launch(app);
        var window = app.MainWindow!;
        var view = platform.Views[^1];
        view.SetFocus(true);
        var session = new WindowSession(platform, view, window, FramePacing.SameTime, auditLayout: true);
        session.Frames();
        return new Launched(platform, app, session, typed, seen);
    }

    [Theory]
    [InlineData(KeyBindingStyle.Apple, Key.I, KeyModifiers.Meta | KeyModifiers.Alt)]
    [InlineData(KeyBindingStyle.Pc, Key.I, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(KeyBindingStyle.Pc, Key.F12, KeyModifiers.None)]
    public void The_shortcut_opens_the_tools_before_the_elements_see_it_even_with_a_text_box_focused(KeyBindingStyle keyBindings, Key key, KeyModifiers modifiers)
    {
        var tools = new Tools();
        using var launched = Launch(keyBindings, tools);
        var window = launched.Session.Window;
        Assert.True(window.FocusedElement is TextBox);

        Assert.True(launched.Session.Driver.Press(key, modifiers));

        Assert.Equal([window], tools.Opened);
        Assert.Empty(launched.Seen);
        Assert.Equal("", launched.Typed.Value);
        // The text box keeps focus: opening the tools takes nothing from the app.
        Assert.True(window.FocusedElement is TextBox);
    }

    [Fact]
    public void A_shortcut_held_down_opens_the_tools_once_and_its_repeats_reach_nothing()
    {
        var tools = new Tools();
        using var launched = Launch(KeyBindingStyle.Apple, tools);
        var view = launched.Platform.Views[^1];
        var modifiers = KeyModifiers.Meta | KeyModifiers.Alt;

        Assert.True(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.I, Key.I, modifiers, false, TimeSpan.Zero)));
        Assert.True(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.I, Key.I, modifiers, true, TimeSpan.FromMilliseconds(500))));
        Assert.True(view.SendKey(new KeyEvent(KeyEventKind.Down, Key.I, Key.I, modifiers, true, TimeSpan.FromMilliseconds(530))));

        Assert.Single(tools.Opened);
        Assert.Empty(launched.Seen);
    }

    /// <summary>
    /// Each platform's chord only: the other platform's is any other key (an app may bind Control-Shift-I on the Mac),
    /// as are near misses.
    /// </summary>
    [Theory]
    [InlineData(KeyBindingStyle.Apple, Key.I, KeyModifiers.Control | KeyModifiers.Shift)]
    [InlineData(KeyBindingStyle.Apple, Key.F12, KeyModifiers.None)]
    [InlineData(KeyBindingStyle.Apple, Key.I, KeyModifiers.Meta)]
    [InlineData(KeyBindingStyle.Apple, Key.I, KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift)]
    [InlineData(KeyBindingStyle.Pc, Key.I, KeyModifiers.Meta | KeyModifiers.Alt)]
    [InlineData(KeyBindingStyle.Pc, Key.I, KeyModifiers.Control)]
    [InlineData(KeyBindingStyle.Pc, Key.F12, KeyModifiers.Shift)]
    public void Other_keys_go_to_the_elements(KeyBindingStyle keyBindings, Key key, KeyModifiers modifiers)
    {
        var tools = new Tools();
        using var launched = Launch(keyBindings, tools);

        launched.Session.Driver.Press(key, modifiers);

        Assert.Empty(tools.Opened);
        Assert.Equal([key], launched.Seen);
    }

    [Fact]
    public void Without_tools_the_shortcut_is_any_other_key()
    {
        using var launched = Launch(KeyBindingStyle.Apple, tools: null);

        launched.Session.Driver.Press(Key.I, KeyModifiers.Meta | KeyModifiers.Alt);

        Assert.Equal([Key.I], launched.Seen);
    }

    [Fact]
    public void Tools_set_after_launch_are_opened_from_then_on_and_unset_leave_the_key_to_the_elements_again()
    {
        var tools = new Tools();
        using var launched = Launch(KeyBindingStyle.Pc, tools: null);
        var driver = launched.Session.Driver;

        launched.App.DeveloperTools = tools;
        driver.Press(Key.F12);
        Assert.Single(tools.Opened);
        Assert.Empty(launched.Seen);

        launched.App.DeveloperTools = null;
        driver.Press(Key.F12);
        Assert.Single(tools.Opened);
        Assert.Equal([Key.F12], launched.Seen);
    }
}
