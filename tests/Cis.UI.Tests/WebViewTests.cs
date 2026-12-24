using Cis.Platform;
using Cis.Platform.Headless;
using Cis.Reactive;
using Cis.Testing;
using static Cis.UI.Markup;

namespace Cis.UI.Tests;

/// <summary>
/// A web page in a window: its state as signals, what it may do by itself, where its native view goes, the picture that
/// stands in while something is over it, and focus going in and out. The engine is Headless's, whose pages do what the
/// test says and whose pictures are one color.
/// </summary>
public class WebViewTests
{
    private static readonly Uri s_home = new("https://example.com/");
    private static readonly Uri s_next = new("https://example.com/next");
    private static readonly Color s_page = Color.FromRgb(200, 40, 40);

    private sealed class App
    {
        public WebPage Page = null!;
        public readonly Signal<bool> Covered = new(false);
        public readonly Signal<bool> Enabled = new(true);
        public readonly Signal<bool> Shown = new(true);
    }

    /// <summary>A page of 200 by 100 between two buttons, and a card the app can put over it.</summary>
    private static (UIHarness Ui, App App, HeadlessWebView Native) Make(WebPageOptions? options = null, HeadlessOptions? platform = null)
    {
        var app = new App();
        var ui = new UIHarness(Window("Web", size: new Size(320, 240), content: () =>
        {
            app.Page = UseWebPage(s_home, options: options);
            StackPanel(padding: 20, horizontalAlignment: Alignment.Start, content: () =>
            {
                Button("Before", height: 34);
                WebView(app.Page, width: 200, height: 100, enabled: app.Enabled, visible: app.Shown);
                Button("After", height: 34);
            });
            Dialog(app.Covered, "Over it");
        }), platform);
        ui.Frames();
        var native = Assert.Single(ui.Platform.WebViews!.Views);
        native.PageColor = s_page;
        return (ui, app, native);
    }

    private static Color PixelAt(UIHarness ui, int x, int y)
    {
        var i = ((y * ui.View.PixelWidth) + x) * 4;
        var p = ui.View.Pixels;
        return Color.FromRgba(p[i + 2], p[i + 1], p[i], p[i + 3]);
    }

    [Fact]
    public void A_page_made_in_a_block_loads_when_the_window_opens_and_its_signals_follow_it()
    {
        var (ui, app, native) = Make();
        using var _ = ui;
        Assert.Equal(s_home, native.Url);
        Assert.True(app.Page.IsLoading.Value);
        native.FinishLoading("Home");
        Assert.Equal("Home", app.Page.Title.Value);
        Assert.False(app.Page.IsLoading.Value);
        Assert.Equal(1, app.Page.Progress.Value);
        Assert.False(app.Page.CanGoBack.Value);

        Assert.Equal(WebNavigationDecision.Allow, native.Navigate(s_next));
        ui.Frames();
        native.FinishLoading("Next");
        Assert.Equal(s_next, app.Page.Url.Value);
        Assert.True(app.Page.CanGoBack.Value);
        app.Page.GoBack();
        ui.Frames();
        native.FinishLoading("Home");
        Assert.Equal((s_home, true, false), (app.Page.Url.Value, app.Page.CanGoForward.Value, app.Page.CanGoBack.Value));

        app.Page.Load(s_next);
        ui.Frames();
        native.FailLoading("No connection.");
        Assert.Equal("No connection.", app.Page.Error.Value);
        app.Page.Reload();
        Assert.Null(app.Page.Error.Value);
        ui.Frames();
        native.Crash("It ended.");
        Assert.Equal("It ended.", app.Page.Error.Value);
        Assert.False(app.Page.IsLoading.Value);
    }

    [Fact]
    public void A_page_goes_by_itself_only_to_web_pages_and_opens_no_windows_nor_files()
    {
        var (ui, app, native) = Make();
        using var _ = ui;
        Assert.Equal(WebNavigationDecision.Allow, native.Navigate(s_next));
        Assert.Equal(WebNavigationDecision.Cancel, native.Navigate(new Uri("file:///etc/passwd")));
        Assert.Equal(WebNavigationDecision.Cancel, native.Navigate(new Uri("mailto:a@example.com"), isUserInitiated: false));
        Assert.Empty(ui.Platform.OpenedUrls);
        Assert.Equal(WebNavigationDecision.Cancel, native.Navigate(new Uri("mailto:a@example.com")));
        native.OpenWindow(s_next, isUserInitiated: false);
        native.OpenWindow(new Uri("other:thing"));
        Assert.Single(ui.Platform.OpenedUrls);
        native.OpenWindow(s_next);
        Assert.Equal([new Uri("mailto:a@example.com"), s_next], ui.Platform.OpenedUrls);
        Assert.Null(native.RequestDownload(new WebDownload(s_next, "a.zip", null, null)));

        // The app decides otherwise; files stay out of reach whatever it says.
        app.Page.Navigating = navigation => navigation.Url == s_next ? WebNavigationDecision.OpenOutside : WebNavigationDecision.Allow;
        Assert.Equal(WebNavigationDecision.OpenOutside, native.Navigate(s_next));
        Assert.Equal(3, ui.Platform.OpenedUrls.Count);
        Assert.Equal(WebNavigationDecision.Cancel, native.Navigate(new Uri("file:///etc/passwd")));
        app.Page.Download = download => "/tmp/" + download.SuggestedName;
        var ended = new List<string?>();
        app.Page.DownloadEnded += (_, error) => ended.Add(error);
        var file = new WebDownload(s_next, "a.zip", "application/zip", 12);
        Assert.Equal("/tmp/a.zip", native.RequestDownload(file));
        native.EndDownload(file);
        Assert.Equal([null], ended);
    }

    /// <summary>A page chose the URL: whatever the app's handlers say, no file, no other computer's folder and no program the app didn't name opens for it.</summary>
    [Fact]
    public void A_page_reaches_no_other_app_the_app_didnt_name()
    {
        var (ui, app, native) = Make(new WebPageOptions { OutsideSchemes = ["zoommtg"] });
        using var _ = ui;
        app.Page.Navigating = static _ => WebNavigationDecision.OpenOutside;
        foreach (var refused in (string[])["file:///etc/passwd", "file://server/share/evil.exe", @"\\server\share\evil.exe", "search-ms:query=x",
            "ms-msdt:/id", "ssh://host", "javascript:alert(1)", "data:text/html,hi", "about:blank"])
        {
            Assert.Equal(WebNavigationDecision.Cancel, native.Navigate(new Uri(refused)));
            native.OpenWindow(new Uri(refused));
        }
        // By itself, a page opens neither mail, nor a call, nor an app the app named.
        foreach (var pressed in (string[])["mailto:a@example.com", "tel:+15550100", "ZoomMtg://join?id=1"])
        {
            Assert.Equal(WebNavigationDecision.Cancel, native.Navigate(new Uri(pressed), isUserInitiated: false));
            native.OpenWindow(new Uri(pressed), isUserInitiated: false);
        }
        Assert.Empty(ui.Platform.OpenedUrls);

        native.Navigate(new Uri("mailto:a@example.com"));
        native.Navigate(new Uri("tel:+15550100"));
        native.Navigate(new Uri("ZoomMtg://join?id=1"));
        // A web page, sent out by the app's own decision, needs no press.
        native.Navigate(s_next, isUserInitiated: false);
        Assert.Equal(["mailto", "tel", "zoommtg", "https"], ui.Platform.OpenedUrls.Select(url => url.Scheme));

        foreach (var scheme in (string[])["file", "FILE", "javascript", "data", "zoommtg:", "", "*"])
            Assert.Throws<ArgumentException>(() => new WebPage(new WebPageOptions { OutsideSchemes = [scheme] }));
    }

    [Fact]
    public void Messages_go_only_between_the_app_and_the_origins_it_names()
    {
        var (ui, app, native) = Make(new WebPageOptions { MessageOrigins = ["https://example.com"] });
        using var _ = ui;
        var got = new List<WebMessage>();
        app.Page.MessageReceived += got.Add;
        native.FinishLoading();
        Assert.True(native.SendMessage("""{"a":1}"""));
        app.Page.PostMessage("[1]");
        native.Navigate(new Uri("https://elsewhere.example/"));
        native.FinishLoading();
        Assert.False(native.SendMessage("2"));
        app.Page.PostMessage("[2]");
        Assert.Equal([new WebMessage("""{"a":1}""", "https://example.com")], got);
        Assert.Equal(["[1]"], native.Messages);
        Assert.Throws<ArgumentException>(() => new WebPage(new WebPageOptions { MessageOrigins = ["*"] }));
    }

    [Fact]
    public async Task Scripts_answer_on_the_ui_thread_and_end_with_the_page()
    {
        var (ui, app, native) = Make();
        using var _ = ui;
        native.FinishLoading();
        native.RunsScript = script => script.Contains("throw", StringComparison.Ordinal) ? throw new WebScriptException("no") : "42";
        var answer = app.Page.RunScriptAsync("return 6 * 7");
        var fails = app.Page.RunScriptAsync("throw 1");
        ui.Platform.RunPending();
        Assert.Equal("42", await answer);
        await Assert.ThrowsAsync<WebScriptException>(() => fails);
        var left = app.Page.RunScriptAsync("return 1");
        app.Page.Dispose();
        Assert.True(left.IsCanceled);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => app.Page.RunScriptAsync("return 1"));
    }

    [Fact]
    public void The_native_view_is_where_the_element_is_and_is_clipped_as_it_scrolls()
    {
        WebPage page = null!;
        using var ui = new UIHarness(Window("Web", size: new Size(200, 150), content: () =>
        {
            page = UseWebPage(html: "<p>hi");
            ScrollView(content: () => StackPanel(content: () =>
            {
                Label("Top", height: 100);
                WebView(page, height: 200);
                Label("Bottom", height: 400);
            }));
        }));
        ui.Frames();
        var native = Assert.Single(ui.Platform.WebViews!.Views);
        Assert.Equal("<p>hi", native.Html);
        Assert.Same(ui.View, native.View);
        Assert.Equal(new Rect(0, 100, 200, 200), native.Bounds);
        Assert.Equal(new Rect(0, 100, 200, 50), native.Clip);

        ui.Driver.Scroll(new Point(20, 20), 0, 150);
        ui.Settle();
        Assert.Equal(new Rect(0, -50, 200, 200), native.Bounds);
        Assert.Equal(new Rect(0, 0, 200, 150), native.Clip);
        ui.Driver.Scroll(new Point(20, 20), 0, 400);
        ui.Settle();
        Assert.False(native.IsShown);
        ui.Driver.Scroll(new Point(20, 20), 0, -400);
        ui.Settle();
        Assert.True(native.IsShown);
    }

    [Fact]
    public void Under_a_dialog_a_picture_of_the_page_stands_in_and_the_page_comes_back_after()
    {
        var (ui, app, native) = Make();
        using var _ = ui;
        Assert.True(native.IsShown);
        app.Covered.Value = true;
        // The page stays until its picture is drawn, so nothing blinks.
        ui.Platform.RenderFrames();
        Assert.True(native.IsShown);
        ui.Frames();
        Assert.False(native.IsShown);
        Assert.Equal(1, native.PicturesTaken);
        var dimmed = PixelAt(ui, 24, 60);
        Assert.True(dimmed.R > 2 * dimmed.G, $"The picture shows through the dialog's dimming, not {dimmed}.");

        app.Covered.Value = false;
        ui.Frames();
        Assert.True(native.IsShown);
        Assert.Equal(s_page, PixelAt(ui, 24, 60));
        // Then the picture goes, with its memory.
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Frames();
        Assert.NotEqual(s_page, PixelAt(ui, 24, 60));
    }

    [Fact]
    public void A_page_that_gives_no_picture_in_time_hides_without_one()
    {
        var (ui, app, native) = Make();
        using var _ = ui;
        native.GivesPictures = false;
        app.Covered.Value = true;
        ui.Frames();
        Assert.True(native.IsShown);
        ui.Platform.AdvanceTime(TimeSpan.FromSeconds(1));
        ui.Frames();
        Assert.False(native.IsShown);
        // Late, it isn't taken for a later one.
        native.GivePictures();
        app.Covered.Value = false;
        ui.Frames();
        Assert.True(native.IsShown);
        Assert.NotEqual(s_page, PixelAt(ui, 24, 60));
    }

    [Fact]
    public void Disabled_or_hidden_the_page_takes_no_input()
    {
        var (ui, app, native) = Make();
        using var _ = ui;
        app.Enabled.Value = false;
        ui.Frames();
        Assert.False(native.IsShown);
        Assert.Equal(s_page, PixelAt(ui, 24, 60));
        app.Enabled.Value = true;
        ui.Frames();
        Assert.True(native.IsShown);
        app.Shown.Value = false;
        ui.Frames();
        Assert.False(native.IsShown);
    }

    [Fact]
    public void Menus_in_windows_of_their_own_leave_the_page_live()
    {
        var app = new App();
        using var ui = new UIHarness(Window("Web", size: new Size(240, 200), content: () => StackPanel(content: () =>
        {
            app.Page = UseWebPage(s_home);
            MenuButton(menu: () => MenuItem("One"), text: "Menu");
            WebView(app.Page, width: 200, height: 100);
        })), new HeadlessOptions { SupportsPopupWindows = true });
        ui.Frames();
        var native = Assert.Single(ui.Platform.WebViews!.Views);
        ui.Driver.Click(ui.Driver.Find("Menu"));
        ui.Frames();
        Assert.Single(ui.Window.Popups);
        Assert.True(native.IsShown);
        Assert.Equal(0, native.PicturesTaken);
        // A press in the page is one outside the menu.
        native.Press();
        ui.Frames();
        Assert.Empty(ui.Window.Popups);
        Assert.True(native.HasKeyboard);
    }

    [Fact]
    public void Tab_goes_into_the_page_and_out_of_it_again()
    {
        var (ui, _, native) = Make();
        using var _1 = ui;
        ui.Driver.Click(ui.Driver.Find("Before"));
        ui.Press(Key.Tab);
        Assert.True(native.HasKeyboard);
        Assert.Equal(WebFocus.First, native.FocusedAt);
        // Keys are the page's.
        ui.Press(Key.A);
        Assert.Equal(Key.A, native.Keys[0].Key);
        ui.Press(Key.Tab);
        Assert.False(native.HasKeyboard);
        Assert.True(ui.Driver.Find("After").States.HasFlag(AccessibilityStates.Focused));
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.Equal(WebFocus.Last, native.FocusedAt);
        Assert.True(native.HasKeyboard);

        // The app moving focus elsewhere takes the keyboard back; a press in the page gives it the focus.
        ui.Driver.Click(ui.Driver.Find("Before"));
        Assert.False(native.HasKeyboard);
        native.Press();
        Assert.True(native.HasKeyboard);
        Assert.False(ui.Driver.Find("Before").States.HasFlag(AccessibilityStates.Focused));
    }

    [Fact]
    public void A_page_alone_in_its_window_keeps_the_keyboard_as_tab_goes_round()
    {
        WebPage page = null!;
        using var ui = new UIHarness(Window("Web", size: new Size(200, 150), content: () =>
        {
            page = UseWebPage(s_home);
            WebView(page, autoFocus: true);
        }));
        ui.Frames();
        var native = Assert.Single(ui.Platform.WebViews!.Views);
        Assert.True(native.HasKeyboard);
        ui.Press(Key.Tab, KeyModifiers.Shift);
        Assert.True(native.HasKeyboard);
        Assert.Equal(WebFocus.Last, native.FocusedAt);
    }

    [Fact]
    public void It_reads_as_a_group_with_the_engines_tree_named_by_the_page()
    {
        var (ui, _, native) = Make();
        using var _1 = ui;
        native.FinishLoading("Home");
        ui.Frames();
        var node = ui.Driver.Find("Home", AccessibilityRole.Group);
        Assert.Same(native, node.WebView);
        Assert.Null(ui.Driver.Find("Before").WebView);
    }

    [Fact]
    public async Task A_capture_of_the_window_has_the_page_in_it()
    {
        var (ui, _, native) = Make();
        using var _1 = ui;
        var capture = ui.Platform.RunAsApp(() => ui.Window.CaptureShownAsync());
        ui.Platform.RunUntil(capture, frames: true);
        var (frame, _) = await capture;
        var i = ((60 * frame.PixelWidth) + 24) * 4;
        Assert.Equal((40, 40, 200), (frame.Pixels[i], frame.Pixels[i + 1], frame.Pixels[i + 2]));
        // The page showed all along.
        Assert.True(native.IsShown);
    }

    [Theory]
    [InlineData(false, null, "Pages don't show inside apps on this system.")]
    [InlineData(true, "The engine isn't installed.", "The engine isn't installed.")]
    public async Task Without_an_engine_it_says_so_and_offers_the_browser(bool has, string? problem, string says)
    {
        WebPage page = null!;
        using var ui = new UIHarness(Window("Web", size: new Size(400, 300), content: () =>
        {
            page = UseWebPage(s_home);
            WebView(page);
        }), new HeadlessOptions { HasWebViews = has, WebViewProblem = problem });
        ui.Frames();
        Assert.Equal(says, page.Problem.Value);
        ui.Driver.Click(ui.Driver.Find("Open in Browser", AccessibilityRole.Button));
        Assert.Equal([s_home], ui.Platform.OpenedUrls);
        await Assert.ThrowsAsync<InvalidOperationException>(() => page.RunScriptAsync("return 1"));
        if (!has) return;

        // Installed meanwhile, the next page loads.
        ui.Platform.WebViews!.Problem = null;
        page.Load(s_next);
        ui.Frames();
        Assert.Null(page.Problem.Value);
        Assert.Equal(s_next, Assert.Single(ui.Platform.WebViews.Views).Url);
        Assert.True(ui.Platform.WebViews.Views[0].IsShown);
    }

    [Fact]
    public void A_page_shows_in_the_view_given_it_last_and_goes_with_its_block()
    {
        var second = new Signal<bool>(false);
        var built = new Signal<bool>(true);
        using var ui = new UIHarness(Window("Web", size: new Size(200, 150), content: () => Show(() => built.Value, () =>
        {
            var page = UseWebPage(s_home);
            StackPanel(content: () =>
            {
                WebView(page, height: 50);
                Show(() => second.Value, () => WebView(page, height: 60));
            });
        })));
        ui.Frames();
        var native = Assert.Single(ui.Platform.WebViews!.Views);
        Assert.Equal(50, native.Bounds.Height);
        second.Value = true;
        ui.Frames();
        Assert.Equal(new Rect(0, 50, 200, 60), native.Bounds);
        Assert.True(native.IsShown);
        built.Value = false;
        ui.Frames();
        Assert.True(native.IsDisposed);
        Assert.Empty(ui.Platform.WebViews.Views);
    }

    [Fact]
    public void A_still_window_with_a_page_asks_for_no_frames_and_allocates_nothing_for_it()
    {
        var app = new App();
        var color = new Signal<Color>(Color.FromRgb(1, 2, 3));
        using var ui = new UIHarness(Window("Web", size: new Size(240, 200), content: () => StackPanel(content: () =>
        {
            app.Page = UseWebPage(s_home);
            WebView(app.Page, width: 200, height: 100);
            Box(height: 20, background: color);
        })), checkFrames: false);
        ui.Frames();
        Assert.False(ui.Window.IsFrameRequested);
        var step = 0;
        void Frame()
        {
            color.Value = (++step & 1) == 0 ? Color.FromRgb(1, 2, 3) : Color.FromRgb(3, 2, 1);
            ui.Platform.RenderFrames();
        }
        for (var i = 0; i < 100; i++) Frame();
        Assert.Equal(0, Allocations.Measure(() => { for (var i = 0; i < 50; i++) Frame(); }));
    }
}
